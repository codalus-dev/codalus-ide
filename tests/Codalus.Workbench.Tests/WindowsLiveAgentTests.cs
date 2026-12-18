using System.Diagnostics;
using Codalus.Platform;
using Codalus.Workbench.Previewer;

namespace Codalus.Workbench.Tests;

/// <summary>samples/WindowsDesktop's Windows Forms app, copied and built once (on Windows).</summary>
public sealed class WinFormsFixture : IAsyncLifetime
{
    private readonly string _root = Path.Combine(RealPath.Resolve(Path.GetTempPath()), "codalus-winforms-" + Guid.NewGuid().ToString("N"));

    public string Folder => Path.Combine(_root, "WindowsDesktop");

    public string App => Path.Combine(Folder, "WinFormsApp");

    public string AppDll { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CopyDirectory(Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "samples", "WindowsDesktop"), Folder);
        Codalus.Tests.FixtureSdk.Pin(_root);
        var (code, output) = await AvaloniaFixture.DotnetAsync("build", Path.Combine(App, "WinFormsApp.csproj"), "-nologo", "-v", "quiet");
        Assert.True(code == 0, output);
        AppDll = (await Codalus.Tests.MSBuildQuery.RunAsync(Path.Combine(App, "WinFormsApp.csproj"), ["TargetPath"])).Property("TargetPath");
        Assert.True(File.Exists(AppDll), AppDll);
    }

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
/// M72c (ADR 0136): the live agent in Windows Forms and WinUI 3 apps (<c>Codalus.Windows.LiveAgent</c>, in
/// <c>liveagent/</c> beside the WPF previewer). It leaves a process that is neither kind of app alone (every OS); on
/// Windows, in samples/WindowsDesktop's running Windows Forms app, through the IDE's <see cref="LiveSession"/>: its form,
/// the controls (a user control's own included), their properties with their sources, a value set and refused, the
/// highlight and pick mode, and the paths Go to XAML follows into <c>InitializeComponent</c>.
/// </summary>
public sealed class WindowsLiveAgentTests(WinFormsFixture winForms, ITestOutputHelper output) : IClassFixture<WinFormsFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The agent as the build puts it beside the WPF previewer.</summary>
    public static string Agent => Path.Combine(Path.GetDirectoryName(WpfFixture.Previewer)!, "liveagent", PreviewService.WindowsLiveAgentFileName);

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done, string what, int seconds = 60)
    {
        var watch = Stopwatch.StartNew();
        Exception? last = null;
        while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            try
            {
                var value = await read();
                if (done(value))
                {
                    return value;
                }
            }
            catch (PreviewerException ex)
            {
                last = ex; // the app hasn't opened its form yet
            }

            await Task.Delay(250, Ct);
        }

        throw new TimeoutException(what + (last is null ? string.Empty : ": " + last.Message));
    }

    [Fact]
    public async Task The_agent_leaves_a_dotnet_process_that_is_neither_kind_of_app_alone()
    {
        // This test's own program has neither Windows Forms nor WinUI: with the hook it ends as it does without it, and
        // it keeps the port for the app (dotnet watch and its builds get the app's environment).
        Assert.True(File.Exists(Agent), "Build the solution first: " + Agent);
        var (plainExit, _) = await RunHelpAsync(hook: false);
        var (hookedExit, error) = await RunHelpAsync(hook: true);
        Assert.DoesNotContain("Codalus live agent", error, StringComparison.Ordinal);
        Assert.Equal(plainExit, hookedExit);
    }

    private static async Task<(int ExitCode, string Error)> RunHelpAsync(bool hook)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(typeof(WindowsLiveAgentTests).Assembly.Location);
        start.ArgumentList.Add("--help");
        if (hook)
        {
            start.Environment["DOTNET_STARTUP_HOOKS"] = Agent;
            start.Environment["CODALUS_LIVE_AGENT_PORT"] = "1";
            start.Environment["CODALUS_LIVE_AGENT_TOKEN"] = "token";
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync(Ct);
        var standardOutput = process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        _ = await standardOutput;
        return (process.ExitCode, await error);
    }

    [Fact]
    public async Task A_running_windows_forms_app_shows_its_controls_and_properties_takes_a_value_and_gives_their_paths()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows Forms apps run on Windows only (D31).");
        await using var session = LiveSession.Start(Agent) ?? throw new InvalidOperationException("No agent.");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Connected += (_, _) => connected.TrySetResult();
        session.Disconnected += (_, _) => disconnected.TrySetResult();

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(winForms.AppDll)! };
        start.ArgumentList.Add(winForms.AppDll);
        foreach (var (name, value) in session.Environment(null))
        {
            start.Environment[name] = value;
        }

        // Collected and written while the test runs: a line after it ends would have no test to go to.
        var appOutput = new System.Text.StringBuilder();
        using var app = Process.Start(start)!;
        app.OutputDataReceived += (_, e) => { lock (appOutput) { appOutput.AppendLine("[app] " + e.Data); } };
        app.ErrorDataReceived += (_, e) => { lock (appOutput) { appOutput.AppendLine("[app] " + e.Data); } };
        app.BeginOutputReadLine();
        app.BeginErrorReadLine();
        try
        {
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);

            // The agent connects before Main; it answers once the app has opened its form.
            var windows = await EventuallyAsync(() => session.WindowsAsync(Ct), w => w.Count > 0, "the app's form");
            var window = Assert.Single(windows);
            Assert.Equal("WinFormsApp.MainForm", window.Type);
            Assert.Equal("Counter", window.Title);

            // The tree: the form's controls, and the user control's own; Windows Forms has no templates.
            var tree = await session.TreeAsync(window.Id, visual: false, Ct);
            Assert.Equal("MainForm", tree[0].Type);
            Assert.Equal(0, tree[0].ParentId);
            var reset = Assert.Single(tree, n => n.Name == "resetButton");
            Assert.Equal("Button", reset.Type);
            var counter = Assert.Single(tree, n => n.Name == "counterControl");
            Assert.Equal("CounterControl", counter.Type);
            var increment = Assert.Single(tree, n => n.Name == "incrementButton");
            Assert.Equal(counter.Id, increment.ParentId);
            Assert.DoesNotContain(tree, n => n.Templated);
            Assert.Equal(tree.Count, (await session.TreeAsync(window.Id, visual: true, Ct)).Count);

            // Properties, as the Properties window has them, and where their values come from.
            var properties = await session.PropertiesAsync(reset.Id, Ct);
            Assert.Equal("Reset", properties.Single(p => p.Name == "Text").Value);
            Assert.Equal("Local", properties.Single(p => p.Name == "Text").Source);
            Assert.Equal("Default", properties.Single(p => p.Name == "Cursor").Source);
            Assert.Equal("Local", properties.Single(p => p.Name == "Location").Source);

            // A value set from text, through the property's converter; a bad one is refused with the reason.
            await session.SetAsync(reset.Id, "Text", "Start over", Ct);
            Assert.Equal("Start over", (await session.PropertiesAsync(reset.Id, Ct)).Single(p => p.Name == "Text").Value);
            await session.SetAsync(reset.Id, "Location", "20, 80", Ct);
            Assert.Equal("20, 80", (await session.PropertiesAsync(reset.Id, Ct)).Single(p => p.Name == "Location").Value);
            await Assert.ThrowsAsync<PreviewerException>(() => session.SetAsync(reset.Id, "Location", "not a point", Ct));
            await Assert.ThrowsAsync<PreviewerException>(() => session.SetAsync(reset.Id, "NoSuchProperty", "1", Ct));

            // The highlight goes on and off; pick mode turns on and off.
            await session.HighlightAsync(reset.Id, Ct);
            await session.HighlightAsync(null, Ct);
            await session.PickAsync(on: true, Ct);
            await session.PickAsync(on: false, Ct);

            // Go to XAML's paths: the class whose InitializeComponent creates the control, and its name.
            var path = await session.PathAsync(reset.Id, Ct);
            Assert.Equal("WinFormsApp.MainForm", path.WindowType);
            Assert.Equal("resetButton", path.Steps[^1].Name);
            var inner = await session.PathAsync(increment.Id, Ct);
            Assert.Equal("WinFormsApp.Controls.CounterControl", inner.WindowType);
            Assert.Equal("incrementButton", inner.Steps[^1].Name);
            Assert.Equal("WinFormsApp.MainForm", (await session.PathAsync(counter.Id, Ct)).WindowType); // the instance is the form's
            Assert.Equal("WinFormsApp.MainForm", (await session.PathAsync(window.Id, Ct)).WindowType);

            // What Windows Forms apps don't have: no failed bindings, no XAML to reload, no style explanation.
            Assert.Empty(await session.BindingFailuresAsync(Ct));
            Assert.Equal(LiveReloadOutcome.NotApplicable, (await session.ReloadAsync("-", "-", "-", false, "<Window />", Ct)).Outcome);
            var notYet = await Assert.ThrowsAsync<PreviewerException>(() => session.StylesAsync(reset.Id, Ct));
            Assert.Contains("Windows Forms", notYet.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (!app.HasExited)
            {
                ProcessTree.Kill(app);
            }

            app.WaitForExit();
            lock (appOutput)
            {
                output.WriteLine(appOutput.ToString());
            }
        }

        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(session.IsConnected);
    }
}
