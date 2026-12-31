using System.Diagnostics;
using Codalus.Workbench.Previewer;

namespace Codalus.Workbench.Tests;

/// <summary>
/// samples/Maui copied to a temp folder, its library of pages (MauiViews, a plain net10.0 library: no workload) built
/// once for the test class. The MAUI previewer runs on every OS (ADR 0134).
/// </summary>
public sealed class MauiFixture : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-maui-" + Guid.NewGuid().ToString("N"));

    public string Folder => Path.Combine(_root, "Maui");

    public string Views => Path.Combine(Folder, "MauiViews");

    public string App => Path.Combine(Folder, "TodoApp");

    public string ViewsDll { get; private set; } = string.Empty;

    /// <summary>The MAUI previewer built with the repository.</summary>
    public static string Previewer => Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "src", "Codalus.Previewer.Maui", "bin",
        DiagnosticsFixture.Metadata("CodalusConfiguration"), "net11.0", PreviewService.MauiPreviewerFileName);

    public async ValueTask InitializeAsync()
    {
        Assert.True(File.Exists(Previewer), "Build the solution first: " + Previewer);
        CopyDirectory(Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "samples", "Maui"), Folder);
        Codalus.Tests.FixtureSdk.Pin(_root);
        var project = Path.Combine(Views, "MauiViews.csproj");
        var (code, output) = await AvaloniaFixture.DotnetAsync("build", project, "-nologo", "-v", "quiet");
        Assert.True(code == 0, output);
        ViewsDll = (await Codalus.Tests.MSBuildQuery.RunAsync(project, ["TargetPath"])).Property("TargetPath");
        Assert.True(File.Exists(ViewsDll), ViewsDll);
    }

    /// <summary>How the IDE starts the MAUI previewer for a file of <paramref name="project"/> (<see cref="PreviewService.LaunchFor"/>).</summary>
    public PreviewerLaunch Launch(string project, string assembly, string? appXaml, params string[] libraries) => PreviewService.LaunchFor(
        new PreviewTarget(Path.Combine(Path.GetDirectoryName(project)!, "Page.xaml"), project, project, assembly, assembly.Length > 0 ? assembly : Previewer, Previewer, "/Page.xaml")
        {
            Dialect = PreviewDialect.Maui,
            AppXaml = appXaml,
            Libraries = libraries,
        },
        null);

    public ValueTask DisposeAsync()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source).Where(d => Path.GetFileName(d) is not ("bin" or "obj")))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}

/// <summary>
/// M72a (ADR 0134): the .NET MAUI previewer's designer host, driven by the IDE's <see cref="PreviewerSession"/> over
/// Avalonia's remote protocol: a library's page with its own control and the app's colors and styles, at a phone's
/// size or its design size, its design-time properties, edits answered by new frames, the loader's errors with their
/// positions and recovery, what only the compiled class has (an event handler) skipped, an app's own page without a
/// build, resource dictionaries, hit testing and bounds through the XAML's paths, light and dark, and the scale.
/// </summary>
public sealed class MauiPreviewerTests(MauiFixture maui, ITestOutputHelper output) : IClassFixture<MauiFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string AppXaml => Path.Combine(maui.App, "App.xaml");

    private async Task<PreviewerSession> StartAsync(string? project = null, string? assembly = null, bool withApp = true, double scale = 1)
    {
        var session = await PreviewerSession.StartAsync(
            maui.Launch(project ?? Path.Combine(maui.Views, "MauiViews.csproj"), assembly ?? maui.ViewsDll, withApp ? AppXaml : null), scale, s_timeout, Ct);
        session.Log += (_, line) => output.WriteLine("[designer] " + line);
        return session;
    }

    private async Task<PreviewUpdateResult> ShowAsync(PreviewerSession session, string xaml, string path = "/Views/TodoPage.xaml", string? assembly = null)
    {
        var result = await session.UpdateXamlAsync(xaml, assembly ?? maui.ViewsDll, path, s_timeout, Ct);
        output.WriteLine($"{path}: {(result.Succeeded ? "ok" : result.Error)} in {result.Elapsed.TotalMilliseconds:0} ms");
        return result;
    }

    /// <summary>
    /// Waits for the previewer's line that names <paramref name="text"/> and returns the output before it. The line is
    /// on the previewer's stderr, read apart from the answer on its socket, so it can come in after the answer (macOS
    /// CI, PR #768's run 49923403572); its lines come in order, so the output before it is all the earlier loads said.
    /// </summary>
    private static async Task<string> OutputBeforeAsync(PreviewerSession session, string text)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var output = session.RecentOutput;
            var at = output.IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
            {
                return output[..at];
            }

            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), $"No line names {text} after {waited.ElapsedMilliseconds} ms; the output:\n{output}");
            await Task.Delay(50, Ct);
        }
    }

    private string TodoPage => File.ReadAllText(Path.Combine(maui.Views, "Views", "TodoPage.xaml"));

    private static PreviewPathStep[] PathOf(params string[] steps) =>
        [.. steps.Select(s => s.Split(':')).Select(p => new PreviewPathStep(p[0], p.Length > 1 ? int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture) : 0))];

    private static readonly PreviewPathStep[] s_add = PathOf("TodoPage", "Grid", "Grid", "Button");

    private static IEnumerable<byte[]> Within(PreviewFrame frame, PreviewRect rect)
    {
        for (var y = (int)rect.Y; y < (int)(rect.Y + rect.Height) && y < frame.Height; y++)
        {
            for (var x = (int)rect.X; x < (int)(rect.X + rect.Width) && x < frame.Width; x++)
            {
                yield return frame.Data.AsSpan(y * frame.Stride + x * 4, 4).ToArray();
            }
        }
    }

    private static bool Has(PreviewFrame frame, Func<byte, byte, byte, bool> pixel) => frame.Data.Chunk(4).Any(p => pixel(p[0], p[1], p[2]));

    /// <summary>The frame's most common colors (as RGB), for a failed color check to say what it drew (macOS CI, run 49798391907).</summary>
    private static string Colors(PreviewFrame frame) => $"{frame.Format} {frame.Width}x{frame.Height}, its colors: " + string.Join(", ", frame.Data.Chunk(4)
        .GroupBy(p => (p[0], p[1], p[2])).OrderByDescending(g => g.Count()).Take(8)
        .Select(g => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{g.Key.Item1:X2}{g.Key.Item2:X2}{g.Key.Item3:X2} ×{g.Count()}")));

    [Fact]
    public async Task A_page_renders_at_a_phones_size_follows_edits_and_reports_errors()
    {
        var started = Stopwatch.StartNew();
        await using var session = await StartAsync();
        var xaml = TodoPage;
        var first = await ShowAsync(session, xaml);
        Assert.True(first.Succeeded, first.Error + "\n" + session.RecentOutput);
        output.WriteLine($"first frame in {started.Elapsed.TotalSeconds:0.0} s");
        Assert.NotNull(first.Frame);
        Assert.Equal((390, 844), (first.Frame!.Width, first.Frame.Height)); // no d:DesignWidth: a phone
        Assert.Equal(PreviewPixelFormat.Rgba8888, first.Frame.Format);

        // The app's Styles.xaml gives the button its Primary color (#512BD4).
        Assert.True(Has(first.Frame, (r, g, b) => r is > 70 and < 90 && g is > 35 and < 50 && b > 200), "the button has App.xaml's Primary color: " + Colors(first.Frame) + "\n" + session.RecentOutput);

        // The root is of its x:Class: the library's own control (Badge, in a clr-namespace without an assembly) and
        // the class's event handler (Clicked="OnAddClicked") are found, so the loader has nothing to report (checked
        // below, once a later line proves these loads' lines have all arrived). The badge has no count yet (no data
        // context): with one, the library's own code gives it its text.
        var counted = await ShowAsync(session, xaml.Replace("Count=\"{Binding RemainingCount}\"", "Count=\"3\"", StringComparison.Ordinal));
        Assert.True(counted.Succeeded, counted.Error);
        Assert.True(Has(counted.Frame!, (r, g, b) => r > 240 && g is > 150 and < 180 && b < 20), "the orange badge is drawn: " + Colors(counted.Frame!) + "\n" + session.RecentOutput);

        // A handler the class doesn't have is skipped and logged, not an error.
        var missing = await ShowAsync(session, xaml.Replace("OnAddClicked", "OnRemoveClicked", StringComparison.Ordinal));
        Assert.True(missing.Succeeded, missing.Error);
        var before = await OutputBeforeAsync(session, "OnRemoveClicked");
        Assert.DoesNotContain("Badge", before, StringComparison.Ordinal);
        Assert.DoesNotContain("OnAddClicked", before, StringComparison.Ordinal);

        // Each edit is answered by a frame that shows it.
        var edited = await ShowAsync(session, xaml.Replace("Text=\"Add\"", "Text=\"Add a to-do item\"", StringComparison.Ordinal));
        Assert.True(edited.Succeeded, edited.Error);
        Assert.False(edited.Frame!.Data.AsSpan().SequenceEqual(first.Frame.Data), "the edit changed the frame");

        // d:DesignWidth/d:DesignHeight size the preview; d: properties apply.
        var designed = xaml
            .Replace("x:Class=", "xmlns:d=\"http://schemas.microsoft.com/dotnet/2021/maui/design\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"d\" d:DesignWidth=\"600\" d:DesignHeight=\"400\" x:Class=", StringComparison.Ordinal)
            .Replace("Text=\"Remaining\"", "Text=\"Remaining\" d:Text=\"Left to do, a long design-time text\"", StringComparison.Ordinal);
        var sized = await ShowAsync(session, designed);
        Assert.True(sized.Succeeded, sized.Error + "\n" + session.RecentOutput);
        Assert.Equal((600, 400), (sized.Frame!.Width, sized.Frame.Height));
        var label = await session.BoundsAsync(PathOf("TodoPage", "Grid", "HorizontalStackLayout", "Label"), Ct);
        Assert.True(label is { Width: > 150 }, "d:Text is the label's text: " + label);

        // An unknown property: the loader's error with its line; the last good frame stays.
        var lines = xaml.Split('\n');
        var buttonLine = Array.FindIndex(lines, l => l.Contains("Text=\"Add\"", StringComparison.Ordinal)) + 1;
        var unknown = await ShowAsync(session, xaml.Replace("Text=\"Add\"", "Text=\"Add\" Colour=\"Red\"", StringComparison.Ordinal));
        Assert.False(unknown.Succeeded);
        Assert.Contains("Colour", unknown.Error, StringComparison.Ordinal);
        Assert.Equal(buttonLine, unknown.Line);

        // Malformed XAML: the XML reader's position.
        var malformed = await ShowAsync(session, xaml.Replace("</Grid>\n</ContentPage>", "</Grd>\n</ContentPage>", StringComparison.Ordinal).Replace("  </Grid>\n</ContentPage>", "  </Grd>\n</ContentPage>", StringComparison.Ordinal));
        Assert.False(malformed.Succeeded);
        Assert.NotNull(malformed.Line);

        // And back.
        var recovered = await ShowAsync(session, xaml);
        Assert.True(recovered.Succeeded, recovered.Error);
        Assert.Equal((390, 844), (recovered.Frame!.Width, recovered.Frame.Height));
    }

    [Fact]
    public async Task Hits_and_bounds_follow_the_xamls_paths_both_ways()
    {
        await using var session = await StartAsync();
        var shown = await ShowAsync(session, TodoPage);
        Assert.True(shown.Succeeded, session.RecentOutput);

        // XAML → preview: the button's bounds through its path from the root (named by x:Class).
        var button = await session.BoundsAsync(s_add, Ct);
        Assert.True(button is { Width: > 0, Height: > 0 }, "the button's bounds: " + button + "\n" + session.RecentOutput);
        Assert.True(button!.Value.X > 195, "the button is in the right column: " + button);
        Assert.True(button.Value.Y > 700, "the button is in the bottom row: " + button);

        // Preview → XAML: a click on the button lands on the button the XAML declares.
        var hit = await session.HitTestAsync(button.Value.X + button.Value.Width / 2, button.Value.Y + button.Value.Height / 2, Ct);
        Assert.NotNull(hit);
        Assert.Equal(["TodoPage", "Grid", "Grid", "Button"], hit!.Path.Select(s => s.Type));
        Assert.Equal(button.Value, hit.Bounds);

        // The named entry, and an element that isn't there.
        var entry = await session.BoundsAsync(PathOf("TodoPage", "Grid", "Grid", "Entry"), Ct);
        Assert.True(entry is { Width: > 0, Height: > 0 }, "the entry's bounds: " + entry);

        // The entry is drawn (its border and placeholder, from the MAUI backend's own styles), not only laid out.
        Assert.True(Within(shown.Frame!, entry!.Value).Any(p => p[0] < 200), "the entry is drawn at " + entry);
        hit = await session.HitTestAsync(entry!.Value.X + 4, entry.Value.Y + entry.Value.Height / 2, Ct);
        Assert.True(hit?.Path[^1].Name == "NewTitleEntry", "the entry is hit: " + string.Join("/", hit?.Path.Select(p => $"{p.Type}:{p.Ordinal}:{p.Name}") ?? []) + " in " + entry);
        Assert.Null(await session.BoundsAsync(PathOf("TodoPage", "Grid", "Grid", "Button:3"), Ct));

        // The badge, the library's own control.
        var badge = await session.BoundsAsync(PathOf("TodoPage", "Grid", "HorizontalStackLayout", "Badge"), Ct);
        Assert.True(badge is { Height: > 0 }, "the badge's bounds: " + badge);
    }

    [Fact]
    public async Task An_apps_own_page_previews_without_a_build_and_follows_light_and_dark()
    {
        // TodoApp's targets are a device's: nothing of its own is built, its page previews with MAUI's types.
        var page = """
            <?xml version="1.0" encoding="utf-8" ?>
            <ContentPage xmlns="http://schemas.microsoft.com/dotnet/2021/maui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2009/xaml"
                         x:Class="TodoApp.AboutPage"
                         BackgroundColor="{AppThemeBinding Light=White, Dark=Black}">
              <VerticalStackLayout Padding="24" Spacing="12">
                <Label Text="About" FontSize="32" TextColor="{AppThemeBinding Light=Black, Dark=White}" />
                <Button Text="OK" />
              </VerticalStackLayout>
            </ContentPage>
            """;
        await using var session = await StartAsync(Path.Combine(maui.App, "TodoApp.csproj"), assembly: string.Empty);
        var light = await ShowAsync(session, page, "/AboutPage.xaml", assembly: string.Empty);
        Assert.True(light.Succeeded, light.Error + "\n" + session.RecentOutput);
        Assert.True(Has(light.Frame!, (r, g, b) => r > 250 && g > 250 && b > 250), "a light page: " + Colors(light.Frame!));

        Assert.True(await session.SetThemeAsync("Dark", Ct), "the previewer answers the theme");
        var dark = await ShowAsync(session, page, "/AboutPage.xaml", assembly: string.Empty);
        Assert.True(dark.Succeeded, dark.Error);
        var pixels = dark.Frame!.Data.Chunk(4).ToList();
        Assert.True(pixels.Count(p => p[0] < 10 && p[1] < 10 && p[2] < 10) > pixels.Count / 2, "a dark page");

        // The app's own resource dictionaries preview as what they hold; App.xaml says what it is.
        var colors = await ShowAsync(session, File.ReadAllText(Path.Combine(maui.App, "Resources", "Styles", "Colors.xaml")), "/Resources/Styles/Colors.xaml", assembly: string.Empty);
        Assert.True(colors.Succeeded, colors.Error);
        Assert.NotNull(colors.Frame);
        var app = await ShowAsync(session, File.ReadAllText(AppXaml), "/App.xaml", assembly: string.Empty);
        Assert.True(app.Succeeded, app.Error);
    }

    private const string AppShell = """
        <Shell x:Class="TodoApp.AppShell"
               xmlns="http://schemas.microsoft.com/dotnet/2021/maui"
               xmlns:x="http://schemas.microsoft.com/winfx/2009/xaml"
               xmlns:local="clr-namespace:TodoApp"
               xmlns:views="clr-namespace:MauiViews.Views;assembly=MauiViews"
               xmlns:s="clr-namespace:System;assembly=System.Private.Uri"
               Title="Todo">
          <ShellContent Title="Todo" ContentTemplate="{DataTemplate PAGE}" Route="Page" />
        </Shell>
        """;

    private async Task<(PreviewUpdateResult Shown, PreviewerSession Session)> ShowAppShellAsync(string page, params string[] libraries)
    {
        var session = await PreviewerSession.StartAsync(maui.Launch(Path.Combine(maui.App, "TodoApp.csproj"), string.Empty, AppXaml, libraries), 1, s_timeout, Ct);
        session.Log += (_, line) => output.WriteLine("[designer] " + line);
        return (await ShowAsync(session, AppShell.Replace("PAGE", page, StringComparison.Ordinal), "/AppShell.xaml", assembly: string.Empty), session);
    }

    [Fact]
    public async Task An_apps_shell_shows_the_page_of_a_library_and_doesnt_hold_the_library()
    {
        // The app isn't built, so the library's folder is all that says where MauiViews is (nightly, run 52787117293).
        var (shown, session) = await ShowAppShellAsync("views:TodoPage", maui.ViewsDll);
        await using var _ = session;
        Assert.True(shown.Succeeded, shown.Error + "\n" + session.RecentOutput);
        Assert.True(Has(shown.Frame!, (r, g, b) => r > 240 && g is > 150 and < 180 && b < 20), "TodoPage's orange badge is drawn: " + Colors(shown.Frame!) + "\n" + session.RecentOutput);

        // The app's next build replaces the library while its shell is previewed: Windows locks a file that's loaded by its path.
        using var file = new FileStream(maui.ViewsDll, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
    }

    [Theory]
    [InlineData("local:MainPage", "Could not locate type for local:MainPage")] // the app's own page
    [InlineData("views:TodoPage", "Could not locate type for views:TodoPage")] // a library that isn't built yet
    [InlineData("s:Uri", "The page of Todo couldn't be made")] // no parameterless constructor, as a page that asks for services
    public async Task An_apps_shell_previews_when_its_page_cant_be_made(string page, string logged)
    {
        var (shown, session) = await ShowAppShellAsync(page);
        await using var _ = session;
        Assert.True(shown.Succeeded, shown.Error + "\n" + session.RecentOutput);
        Assert.NotNull(shown.Frame);
        await OutputBeforeAsync(session, logged);

        // An error of the shell's own is still one.
        var wrong = await ShowAsync(session, AppShell.Replace("PAGE", page, StringComparison.Ordinal).Replace("Route=", "Colour=\"Red\" Route=", StringComparison.Ordinal), "/AppShell.xaml", assembly: string.Empty);
        Assert.False(wrong.Succeeded);
        Assert.Contains("Colour", wrong.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_render_scale_multiplies_the_frame()
    {
        await using var session = await StartAsync(scale: 2, withApp: false);
        var result = await ShowAsync(session, TodoPage);
        Assert.True(result.Succeeded, result.Error + "\n" + session.RecentOutput);
        Assert.Equal((780, 1688, 2d), (result.Frame!.Width, result.Frame.Height, result.Frame.Scale));

        await session.SetScaleAsync(1, Ct);
        result = await ShowAsync(session, TodoPage);
        Assert.Equal((390, 844), (result.Frame!.Width, result.Frame.Height));
    }
}

/// <summary>
/// M72a (ADR 0134) on every OS: which XAML goes to the MAUI previewer (a MAUI app's, or a library's that references
/// MAUI's controls), how its designer host starts (its own runtime, the agent served by the host, the app's App.xaml and
/// the project's folder in its environment), and that an app's own XAML needs no build.
/// </summary>
public sealed class MauiPreviewerRoutingTests
{
    private static Codalus.Projects.Protocol.ProjectInfo Project(string name, bool maui, string outputType = "Library", string[]? frameworks = null, params Codalus.Projects.Protocol.ReferenceInfo[] references) =>
        new(Path.Combine(Path.GetTempPath(), name, name + ".csproj"), name, "Loaded", null, frameworks ?? ["net10.0"], outputType, [], references, [], true)
        {
            UsesMaui = maui,
        };

    private static Codalus.Projects.Protocol.ReferenceInfo Package(string name) =>
        new(Codalus.Projects.Protocol.ReferenceKinds.Package, name, "10.0.110", null, "net10.0", true);

    [Fact]
    public void Maui_apps_and_libraries_xaml_goes_to_the_maui_previewer()
    {
        var app = Project("TodoApp", maui: true, "Exe", ["net10.0-android", "net10.0-ios"]);
        Assert.Equal(PreviewDialect.Maui, PreviewService.DialectOf("/src/TodoApp/AppShell.xaml", app));
        Assert.Equal(PreviewDialect.Maui, PreviewService.DialectOf("/src/MauiViews/Views/TodoPage.xaml", Project("MauiViews", maui: false, references: Package("Microsoft.Maui.Controls"))));

        // An .axaml file, or a project that references Avalonia (Avalonia's MAUI backend included), is Avalonia's.
        Assert.Equal(PreviewDialect.Avalonia, PreviewService.DialectOf("/src/TodoApp/Island.axaml", app));
        Assert.Equal(PreviewDialect.Avalonia, PreviewService.DialectOf("/src/Hybrid/Page.xaml", Project("Hybrid", maui: true, references: Package("Avalonia.Controls.Maui"))));

        // Neither MAUI nor WPF: Avalonia's, as before.
        Assert.Equal(PreviewDialect.Avalonia, PreviewService.DialectOf("/src/Plain/View.xaml", Project("Plain", maui: false)));
    }

    [Fact]
    public void The_maui_designer_host_runs_on_its_own_runtime_and_serves_the_agent()
    {
        var target = new PreviewTarget("/a/Views/Page.xaml", "/a/A.csproj", "/a/A.csproj", "/a/bin/A.dll", "/a/bin/A.dll", "/ide/mauipreviewer/codalus-mauipreviewer.dll", "/Views/Page.xaml")
        {
            Dialect = PreviewDialect.Maui,
            AppXaml = "/app/App.xaml",
        };
        var launch = PreviewService.LaunchFor(target, typeof(PreviewService).Assembly.Location);
        Assert.True(launch.OwnRuntime);
        Assert.True(launch.AgentInHost);
        Assert.Null(launch.Agent);
        Assert.Equal("/a/bin/A.dll", launch.AppAssembly);
        Assert.Equal("/app/App.xaml", launch.Environment![PreviewService.MauiAppXamlVariable]);
        Assert.Equal("/a", launch.Environment[PreviewService.MauiProjectFolderVariable].Replace('\\', '/'));
        Assert.Equal(string.Empty, launch.Environment[PreviewService.MauiLibrariesVariable]);

        // An app's page: no assembly of its own, no App.xaml found.
        var app = PreviewService.LaunchFor(target with { Assembly = string.Empty, AppXaml = null }, null);
        Assert.Equal(string.Empty, app.AppAssembly);
        Assert.Equal(string.Empty, app.Environment![PreviewService.MauiAppXamlVariable]);
        app = PreviewService.LaunchFor(target with { Assembly = string.Empty, Libraries = ["/v/bin/V.dll", "/m/bin/M.dll"] }, null);
        Assert.Equal("/v/bin/V.dll" + Path.PathSeparator + "/m/bin/M.dll", app.Environment![PreviewService.MauiLibrariesVariable]);

        var environment = new Dictionary<string, string?> { [PreviewerSession.StartupHooksVariable] = "/other/hook.dll" };
        PreviewerSession.ApplyAgentEnvironment(environment, launch, 4242, "token");
        Assert.Equal("4242", environment[PreviewerSession.AgentPortVariable]);
        Assert.Equal("/other/hook.dll", environment[PreviewerSession.StartupHooksVariable]); // the host serves the agent: no hook
    }

    [Fact]
    public void A_library_of_several_target_frameworks_is_found_in_the_frameworks_folder()
    {
        var root = Directory.CreateTempSubdirectory("codalus-frameworks-").FullName;
        try
        {
            // What the project says (no framework's), and where net10.0's build puts it.
            var said = Path.Combine(root, "bin", "Debug", "Views.dll");
            Assert.Equal(Path.Combine(root, "bin", "Debug", "net10.0", "Views.dll"), PreviewService.FrameworkOutput(said, "net10.0"));

            // The artifacts layout.
            var artifacts = Directory.CreateDirectory(Path.Combine(root, "artifacts", "bin", "Views", "debug_net10.0")).FullName;
            File.WriteAllText(Path.Combine(artifacts, "Views.dll"), string.Empty);
            Assert.Equal(Path.Combine(artifacts, "Views.dll"), PreviewService.FrameworkOutput(Path.Combine(root, "artifacts", "bin", "Views", "debug", "Views.dll"), "net10.0"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_apps_own_xaml_needs_no_build()
    {
        await using var solutions = new Codalus.Workbench.Projects.SolutionService(() => null);
        var service = new PreviewService(solutions, _ => true, (_, _) => Task.FromResult(true), (_, _, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()));
        var target = new PreviewTarget("/a/AppShell.xaml", "/a/A.csproj", "/a/A.csproj", string.Empty, "/a/A.csproj", MauiFixture.Previewer, "/AppShell.xaml") { Dialect = PreviewDialect.Maui };
        Assert.False(service.NeedsBuild(target));
        Assert.True(service.NeedsBuild(target with { Assembly = "/a/bin/missing.dll", HostAssembly = "/a/bin/missing.dll" }));
    }
}
