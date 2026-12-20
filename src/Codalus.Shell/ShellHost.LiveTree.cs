using Codalus.Projects.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Previewer;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Localization;
using Codalus.Workbench.WinForms;

namespace Codalus.Shell;

/// <summary>
/// The Live Visual Tree and Live Property Explorer (M19b, ADR 0052; WPF in M40b, ADR 0072; MAUI in M72b, ADR 0135): an
/// Avalonia, WPF or MAUI app run or debugged from here gets its live agent (a startup hook: Avalonia's, the WPF
/// previewer's on Windows, or MAUI's) and a
/// <see cref="LiveSession"/> it connects to; the two tool windows show its elements and their properties, highlight the
/// selection in the app, pick an element by clicking it, set values and go to the XAML.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>Whether running and debugging an Avalonia or WPF app adds the live agent (on by default).</summary>
    public const string LiveVisualTreeSetting = "debug.liveVisualTree";

    public LiveTreeViewModel LiveTree { get; private set; } = null!;

    public LivePropertiesViewModel LiveProperties { get; private set; } = null!;

    private LiveSession? _live;

    /// <summary>The project whose app the live session is for (M72c: which kind of app it is).</summary>
    private volatile string? _liveProject;

    /// <summary>The live session of the last Avalonia app run (null before one, or with the setting off).</summary>
    public LiveSession? Live => Volatile.Read(ref _live);

    private void InitializeLiveTree()
    {
        LiveTree = new LiveTreeViewModel(() => Live, GoToXamlAsync);
        LiveProperties = new LivePropertiesViewModel(() => Live)
        {
            OpenStyle = (file, line) => OpenFileAsync(file, preview: false, new Codalus.LanguageServices.Protocol.Position(Math.Max(0, line - 1), 0)),
        };
        LiveTree.SelectionChanged += (_, node) => _ = LiveProperties.ShowAsync(node);
        Runs.ProgramPlan = (info, plan) => AddOffScreen(AddLiveAgent(info, plan));
        InitializeXamlBreakpoints();
    }

    /// <summary>Whether a project is an Avalonia app: it references an Avalonia package itself (an app references Avalonia.Desktop).</summary>
    private bool IsAvaloniaApp(string projectPath) =>
        Solutions.Projects.TryGetValue(projectPath, out var project)
        && project.References.Any(r => r.Kind == ReferenceKinds.Package && r.Name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a project is a .NET MAUI app (<c>UseMaui</c>, or MAUI's controls as a package).</summary>
    private bool IsMauiApp(string projectPath) =>
        Solutions.Projects.TryGetValue(projectPath, out var project) && PreviewService.IsMaui(project);

    /// <summary>
    /// The live agent for a project's app: MAUI's for a MAUI app (M72b); Avalonia's for an Avalonia app; for a WPF app
    /// on Windows (D31) the WPF previewer's, when its .NET is one the agent loads into; else none.
    /// </summary>
    internal string? LiveAgentFor(string projectPath)
    {
        if (IsMauiApp(projectPath))
        {
            // MAUI's agent (M72b, ADR 0135), on any platform MAUI runs the app with here (a MAUI app on Avalonia's
            // backend included: its elements are the XAML's, Avalonia's controls are their drawing).
            return PreviewService.ResolveMauiLiveAgent() ?? WorkloadForNextTime(Codalus.Workbench.Components.Workloads.Maui);
        }

        if (IsAvaloniaApp(projectPath))
        {
            return PreviewService.ResolveAgent();
        }

        if (!OperatingSystem.IsWindows() || !Solutions.Projects.TryGetValue(projectPath, out var project))
        {
            return null;
        }

        if (project.UsesWpf)
        {
            return PreviewService.WpfFrameworkProblem(project) is null ? PreviewService.ResolveWpfPreviewer() ?? WorkloadForNextTime(Codalus.Workbench.Components.Workloads.Desktop) : null;
        }

        // Windows Forms and WinUI 3 (M72c, ADR 0136): one agent for both, on the app's .NET 8 or later; a packaged WinUI
        // app is started by Windows, which doesn't pass the IDE's environment.
        return IsWindowsLiveApp(project) ? PreviewService.ResolveWindowsLiveAgent() ?? WorkloadForNextTime(Codalus.Workbench.Components.Workloads.Desktop) : null;
    }

    /// <summary>Whether a project is a Windows Forms app or an unpackaged WinUI 3 app on .NET (not .NET Framework).</summary>
    private static bool IsWindowsLiveApp(ProjectInfo project) =>
        (project.UsesWinUI && !WindowsApps.IsPackaged(project.WindowsPackageType) || project.UsesWindowsForms)
        && PreviewService.WpfFrameworkProblem(project) is null;

    /// <summary>Whether the app the live tools are connected to is a Windows Forms app (Go to XAML goes to its designer code).</summary>
    private bool LiveAppIsWindowsForms() =>
        _liveProject is { } path && Solutions.Projects.TryGetValue(path, out var project) && project.UsesWindowsForms && !project.UsesWpf && !project.UsesWinUI;

    /// <summary>Whether the connected app takes XAML Hot Reload: WinUI 3 and Windows Forms apps don't (M72c).</summary>
    private bool LiveAppTakesXaml() =>
        _liveProject is not { } path || !Solutions.Projects.TryGetValue(path, out var project) || project.UsesWpf || !(project.UsesWinUI || project.UsesWindowsForms)
        || IsMauiApp(path) || IsAvaloniaApp(path);

    /// <summary>
    /// An Avalonia or WPF app's plan that is about to start (<see cref="RunService.ProgramPlan"/>) gets its live agent and
    /// a new session for this run, which replaces the last run's (any thread).
    /// </summary>
    private LaunchPlan AddLiveAgent(RunInfo info, LaunchPlan plan)
    {
        if (!Workbench.Settings.GetBoolean(LiveVisualTreeSetting, true) || LiveAgentFor(info.Path) is not { } agent)
        {
            return plan;
        }

        if (LiveSession.Start(agent) is not { } session)
        {
            return plan;
        }

        // Swapped atomically: of two starts at once, each ends the session it replaced, so none stays open outside Live
        // (with a read, then a write, both ended the same old session and one of theirs was neither in Live nor ended).
        var previous = Interlocked.Exchange(ref _live, session);
        _liveProject = info.Path;
        _liveGodotGame = null;
        Ui.Post(() => LiveTree.IsGodot = false);
        session.Connected += (_, _) => Ui.Post(() => _ = LiveTree.RefreshAsync());
        session.Disconnected += (_, _) => Ui.Post(() =>
        {
            if (ReferenceEquals(Live, session))
            {
                _ = LiveTree.RefreshAsync();
            }
        });
        session.Picked += (_, e) => Ui.Post(() => _ = LiveTree.SelectAsync(e.Element));
        HookLiveXaml(session);
        HookXamlBreakpoints(session);
        if (previous is not null)
        {
            _ = previous.DisposeAsync().AsTask();
        }

        var environment = new Dictionary<string, string>(plan.Environment, StringComparer.Ordinal);
        foreach (var (name, value) in session.Environment(plan.Environment, XamlBreakpointsAtLaunch()))
        {
            environment[name] = value;
        }

        if (Solutions.Projects.TryGetValue(info.Path, out var wpf) && wpf.UsesWpf && !IsMauiApp(info.Path) && !IsAvaloniaApp(info.Path))
        {
            // WPF (M64b): its XAML's file and lines at run time (a Debug build's BAML has them), and the visual tree's
            // notifications, which XAML breakpoints on elements stop at; WPF reads both before its first XAML.
            environment["ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO"] = "1";
            environment["ENABLE_XAML_DIAGNOSTICS_VISUAL_TREE_NOTIFICATIONS"] = "1";
        }

        return plan with { Environment = environment };
    }

    /// <summary>
    /// Go to XAML: the element's logical path from its window, the window's XAML (the file whose <c>x:Class</c> is the
    /// window's class), and the element there through the C# host's XAML logical tree (as the previewer's selection).
    /// </summary>
    public async Task GoToXamlAsync(LiveNodeViewModel node)
    {
        if (Live is not { IsConnected: true } session)
        {
            return;
        }

        try
        {
            var path = await session.PathAsync(node.Id, CancellationToken.None).ConfigureAwait(true);
            if (_liveGodotGame is { } game)
            {
                await GoToSceneAsync(game, path).ConfigureAwait(true);
                return;
            }

            if (LiveAppIsWindowsForms())
            {
                await GoToDesignerCodeAsync(path).ConfigureAwait(true);
                return;
            }

            if (await Task.Run(() => XamlFileOf(path.WindowType)).ConfigureAwait(true) is not { } file)
            {
                StatusBar.ShowMessage(Localizer.Format("msg.liveTree.noXamlFileDeclaresXClass", "No XAML file declares {0} (x:Class).", path.WindowType), TimeSpan.FromSeconds(6));
                return;
            }

            if (await OpenFileAsync(file, preview: false).ConfigureAwait(true) is not { } editor)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var client = await Languages.ClientAsync(editor.Model.LanguageId ?? XamlLanguageId).ConfigureAwait(true);
            var tree = client is null ? null : await client.XamlLogicalTreeAsync(editor.Model.Uri, timeout.Token).ConfigureAwait(true);
            // The editor's view of a file just opened appears on a later layout pass.
            var controller = await editor.ControllerAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            if (tree is null || PreviewSelection.NodeFor(tree.Nodes, path.Steps) is not { } xaml || controller is null)
            {
                StatusBar.ShowMessage(Localizer.Get("msg.liveTree.theElementIsntInTheWindows", "The element isn't in the window's XAML (a template or code made it)."), TimeSpan.FromSeconds(6));
                return;
            }

            var start = editor.Model.OffsetAt(xaml.Tag.Start);
            var end = editor.Model.OffsetAt(xaml.Tag.End);
            controller.Editor.Select(start, Math.Max(0, end - start));
            controller.Editor.ScrollTo(xaml.Tag.Start.Line + 1, xaml.Tag.Start.Character + 1);
        }
        catch (Exception ex) when (ex is PreviewerException or OperationCanceledException)
        {
            StatusBar.ShowMessage(_liveGodotGame is not null
                ? Localizer.Format("msg.godotLive.goToSceneFailed", "Go to Scene: {0}", ex.Message)
                : Localizer.Format("msg.liveTree.goToXamlFailed", "Go to XAML: {0}", ex.Message), TimeSpan.FromSeconds(6));
        }
    }

    /// <summary>
    /// Go to XAML in a Windows Forms app (M72c): the line of the form's (or user control's) <c>InitializeComponent</c>
    /// that creates the control, or the method itself for a form.
    /// </summary>
    private async Task GoToDesignerCodeAsync(LivePath path)
    {
        var name = path.Steps.Count > 1 ? path.Steps[^1].Name : null;
        var files = Solutions.Projects.Values.SelectMany(p => p.Items).Select(i => i.Path)
            .Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
            .Distinct(SolutionService.PathComparer).ToList();
        var found = await Task.Run(() => WinFormsSourceLocator.Find(
            files.Select(f => (Path: f, Text: File.Exists(f) ? TryReadText(f) : null)).Where(f => f.Text is not null).Select(f => (f.Path, f.Text!)),
            path.WindowType, name)).ConfigureAwait(true);
        if (found is not { } location)
        {
            StatusBar.ShowMessage(Localizer.Format("msg.liveTree.noDesignerCode", "No InitializeComponent of {0} was found in the solution.", path.WindowType), TimeSpan.FromSeconds(6));
            return;
        }

        if (await OpenFileAsync(location.Path, preview: false, new Codalus.LanguageServices.Protocol.Position(location.Line - 1, 0)).ConfigureAwait(true) is { } editor
            && await editor.ControllerAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true) is { } controller)
        {
            // The line's statement selected, as Go to XAML selects the element's tag.
            var document = editor.Model.Text;
            var line = document.GetLineByNumber(Math.Clamp(location.Line, 1, document.LineCount));
            var text = document.GetText(line.Offset, line.Length);
            var start = line.Offset + (text.Length - text.TrimStart().Length);
            controller.Editor.Select(start, text.Trim().Length);
            controller.Editor.ScrollTo(location.Line, 1);
        }
    }

    private static string? TryReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The .axaml or .xaml file of the solution whose root's <c>x:Class</c> is <paramref name="type"/>.</summary>
    private string? XamlFileOf(string type)
    {
        var needle = "x:Class=\"" + type + "\"";
        foreach (var path in Solutions.Projects.Values.SelectMany(p => p.Items).Select(i => i.Path)
                     .Where(p => p.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                     .Distinct(SolutionService.PathComparer))
        {
            try
            {
                if (File.Exists(path) && File.ReadAllText(path).Contains(needle, StringComparison.Ordinal))
                {
                    return path;
                }
            }
            catch (IOException)
            {
            }
        }

        return null;
    }
}
