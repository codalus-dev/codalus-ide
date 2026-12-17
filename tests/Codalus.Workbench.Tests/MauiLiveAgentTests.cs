using System.Diagnostics;
using Codalus.Platform;
using Codalus.Workbench.Previewer;

namespace Codalus.Workbench.Tests;

/// <summary>
/// M72b (ADR 0135): the live agent in MAUI apps, as a startup hook in a real MAUI app (the stand-in app's page, its XAML
/// inflated at run time as a Debug build's is, drawn by Avalonia's MAUI backend on the headless platform), through the
/// IDE's <see cref="LiveSession"/>: windows, the logical and visual trees, bindable properties with their sources, a
/// value set and refused, the highlight and pick mode, the path Go to XAML resolves, failed bindings, and XAML Hot Reload.
/// </summary>
public sealed class MauiLiveAgentTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Configuration => DiagnosticsFixture.Metadata("CodalusConfiguration");

    /// <summary>The agent as the shell ships it: beside the MAUI previewer.</summary>
    public static string Agent => Path.Combine(Path.GetDirectoryName(MauiFixture.Previewer)!, "liveagent", PreviewService.MauiLiveAgentFileName);

    private static string FakeApp => Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "tests", "Codalus.MauiApp.Fake", "bin", Configuration,
        Codalus.Tests.RepoBuild.TargetFramework, "codalus-fake-mauiapp.dll");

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
                last = ex; // the app hasn't made its Application or window yet
            }

            await Task.Delay(250, Ct);
        }

        throw new TimeoutException(what + (last is null ? string.Empty : ": " + last.Message));
    }

    [Fact]
    public async Task The_agent_leaves_a_dotnet_process_that_isnt_a_maui_app_alone()
    {
        // dotnet watch and the builds it runs get the app's environment, the hook and port included: there the agent
        // does nothing, and the process ends as it does without it.
        Assert.True(File.Exists(Agent), "Build the solution first: " + Agent);
        var (plainExit, _) = await RunHelpAsync(hook: false);
        var (hookedExit, error) = await RunHelpAsync(hook: true);
        Assert.DoesNotContain("Codalus MAUI live agent", error, StringComparison.Ordinal);
        Assert.Equal(plainExit, hookedExit);
    }

    /// <summary>This test program's <c>--help</c>, with the agent's hook and port or without.</summary>
    private static async Task<(int ExitCode, string Error)> RunHelpAsync(bool hook)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(typeof(MauiLiveAgentTests).Assembly.Location);
        start.ArgumentList.Add("--help");
        if (hook)
        {
            start.Environment["DOTNET_STARTUP_HOOKS"] = Agent;
            start.Environment[LiveSession.PortVariable] = "1";
            start.Environment[LiveSession.TokenVariable] = "token";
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
    public async Task A_running_maui_app_shows_its_trees_and_properties_takes_values_reports_bindings_and_reloads_its_xaml()
    {
        Assert.True(File.Exists(Agent), "Build the solution first: " + Agent);
        Assert.True(File.Exists(FakeApp), "Build the solution first: " + FakeApp);
        await using var session = LiveSession.Start(Agent) ?? throw new InvalidOperationException("No agent.");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindingsFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Connected += (_, _) => connected.TrySetResult();
        session.BindingsFailed += (_, _) => bindingsFailed.TrySetResult();

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(FakeApp)! };
        start.ArgumentList.Add(FakeApp);
        foreach (var (name, value) in session.Environment(null))
        {
            start.Environment[name] = value;
        }

        // The app's output is written while the test runs: a line after it ends would throw on the thread pool.
        var appOutput = new System.Text.StringBuilder();
        using var app = Process.Start(start)!;
        var answers = System.Threading.Channels.Channel.CreateUnbounded<string>();
        app.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { } line && line.StartsWith("fake\t", StringComparison.Ordinal))
            {
                answers.Writer.TryWrite(line["fake\t".Length..]);
            }

            lock (appOutput)
            {
                appOutput.AppendLine("[app] " + e.Data);
            }
        };
        app.ErrorDataReceived += (_, e) => { lock (appOutput) { appOutput.AppendLine("[app] " + e.Data); } };
        app.BeginOutputReadLine();
        app.BeginErrorReadLine();
        try
        {
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);

            // The agent connects before Main; it answers once the app has its Application and window.
            var windows = await EventuallyAsync(() => session.WindowsAsync(Ct), w => w.Count > 0, "the app's window");
            var window = Assert.Single(windows);
            Assert.Equal("Contoso.Fake.TodoPage", window.Type);
            Assert.Equal("Contoso To-do", window.Title);

            // The logical tree: the window, its page and what the XAML declares.
            var logical = await session.TreeAsync(window.Id, visual: false, Ct);
            Assert.Equal("Window", logical[0].Type);
            Assert.Equal(0, logical[0].ParentId);
            var page = Assert.Single(logical, n => n.Type == "TodoPage");
            var entry = Assert.Single(logical, n => n.Name == "NewItem");
            Assert.Equal("Entry", entry.Type);
            var button = Assert.Single(logical, n => n.Name == "AddButton");
            Assert.Contains(logical, n => n.Type == "CollectionView" && !n.Templated);
            Assert.False(page.Templated);

            // The visual tree also has what a template made: the list's items, templated.
            var visual = await EventuallyAsync(() => session.TreeAsync(window.Id, visual: true, Ct),
                v => v.Any(n => n.Type == "Label" && n.Templated), "the list's items in the visual tree");
            Assert.Contains(visual, n => n.Name == "NewItem" && !n.Templated);

            // Properties and where their values come from.
            var properties = await session.PropertiesAsync(entry.Id, Ct);
            Assert.Equal("Add a to-do", properties.Single(p => p.Name == "Placeholder").Value);
            Assert.Equal("Local", properties.Single(p => p.Name == "Placeholder").Source);
            Assert.Equal("1", properties.Single(p => p.Name == "Grid.Row").Value);
            var heading = Assert.Single(logical, n => n.Name == "Heading");
            var headingProperties = await session.PropertiesAsync(heading.Id, Ct);
            Assert.Equal("To-do", headingProperties.Single(p => p.Name == "Text").Value);
            Assert.Equal("Binding", headingProperties.Single(p => p.Name == "Text").Source);
            Assert.Equal("Default", headingProperties.Single(p => p.Name == "TextColor").Source);
            Assert.True(properties.Single(p => p.Name == "IsFocused").IsReadOnly);

            // A value set from text becomes local; a read-only one and a bad value are refused with the reason.
            await session.SetAsync(entry.Id, "Placeholder", "Something else", Ct);
            await session.SetAsync(entry.Id, "Margin", "4,8", Ct);
            await session.SetAsync(entry.Id, "TextColor", "Red", Ct);
            properties = await session.PropertiesAsync(entry.Id, Ct);
            Assert.Equal("Something else", properties.Single(p => p.Name == "Placeholder").Value);
            Assert.Equal("Local", properties.Single(p => p.Name == "Margin").Source);
            Assert.Equal("#FFFF0000", properties.Single(p => p.Name == "TextColor").Value);
            await Assert.ThrowsAsync<PreviewerException>(() => session.SetAsync(entry.Id, "IsFocused", "True", Ct));
            await Assert.ThrowsAsync<PreviewerException>(() => session.SetAsync(entry.Id, "Opacity", "not a number", Ct));

            // The highlight and pick mode. MAUI's window overlay draws nothing on Avalonia's backend and no tap reaches it,
            // so there the agent puts an Avalonia adorner over the element and takes the window's presses (1.4 hand checks).
            async Task<string> AskAppAsync(string command)
            {
                await app.StandardInput.WriteLineAsync(command.AsMemory(), Ct);
                await app.StandardInput.FlushAsync(Ct);
                return await answers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }

            Assert.Equal(string.Empty, await AskAppAsync("adorned"));
            await session.HighlightAsync(button.Id, Ct);
            Assert.Equal("AddButton", await AskAppAsync("adorned"));
            await session.HighlightAsync(entry.Id, Ct);
            Assert.Equal("NewItem", await AskAppAsync("adorned"));
            await session.HighlightAsync(null, Ct);
            Assert.Equal(string.Empty, await AskAppAsync("adorned"));

            var picked = new TaskCompletionSource<(int Hit, int Element)>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Picked += (_, pick) => picked.TrySetResult(pick);
            await session.PickAsync(on: true, Ct);
            Assert.Equal("ok", await AskAppAsync("tap AddButton"));
            Assert.Equal((button.Id, button.Id), await picked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct));
            Assert.Equal("0", await AskAppAsync("clicks")); // the press picked the button; it didn't press it
            Assert.Equal("ok", await AskAppAsync("tap AddButton")); // the pick ended pick mode: this press reaches it
            Assert.Equal("1", await AskAppAsync("clicks"));
            await session.PickAsync(on: true, Ct);
            await session.PickAsync(on: false, Ct);
            Assert.Equal("ok", await AskAppAsync("tap AddButton")); // pick mode turned off reaches it too
            Assert.Equal("2", await AskAppAsync("clicks"));

            // Go to XAML's path: the XAML's class and the steps from its root, as the XAML declares them; an item the
            // list's template made is reported as the list.
            var path = await session.PathAsync(entry.Id, Ct);
            Assert.Equal("Contoso.Fake.TodoPage", path.WindowType);
            Assert.Equal(["TodoPage", "Grid", "Entry"], path.Steps.Select(s => s.Type));
            Assert.Equal("NewItem", path.Steps[^1].Name);
            var item = visual.First(n => n.Type == "Label" && n.Templated);
            Assert.Equal("CollectionView", (await session.PathAsync(item.Id, Ct)).Steps[^1].Type);

            // The page's failed binding ({Binding Missing}) reached the IDE.
            await bindingsFailed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var failures = await session.BindingFailuresAsync(Ct);
            var missing = Assert.Single(failures, f => f.Path == "Missing");
            Assert.Equal("Text", missing.Property);
            Assert.Equal("Label", missing.ElementType);
            Assert.Contains("Missing", missing.Message, StringComparison.Ordinal);
            Assert.Contains("TodoPage", missing.Ancestors);

            // XAML Hot Reload: the page loaded again from changed XAML; its named field points at the new button.
            var changed = (await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(FakeApp)!, "TodoPage.xaml"), Ct))
                .Replace("Text=\"Add\"", "Text=\"Add it\"", StringComparison.Ordinal)
                .Replace("Placeholder=\"Add a to-do\"", "Placeholder=\"New to-do\"", StringComparison.Ordinal);
            var reloaded = await session.ReloadAsync("-", "-", "-", false, changed, Ct);
            Assert.True(reloaded.Outcome == LiveReloadOutcome.Applied && reloaded.Count == 1, $"{reloaded.Outcome} {reloaded.Count} {reloaded.Message}");
            logical = await session.TreeAsync(window.Id, visual: false, Ct);
            var newButton = Assert.Single(logical, n => n.Name == "AddButton");
            Assert.NotEqual(button.Id, newButton.Id);
            Assert.Equal("Add it", (await session.PropertiesAsync(newButton.Id, Ct)).Single(p => p.Name == "Text").Value);
            Assert.Equal("To-do", (await session.PropertiesAsync(Assert.Single(logical, n => n.Name == "Heading").Id, Ct)).Single(p => p.Name == "Text").Value);

            // XAML that doesn't load leaves the page as it was, with the error's line; a file without x:Class applies to
            // nothing; a class the app doesn't have is refused.
            var broken = changed.Replace("<Entry ", "<Entry Colour=\"Red\" ", StringComparison.Ordinal);
            var failed = await session.ReloadAsync("-", "-", "-", false, broken, Ct);
            Assert.Equal(LiveReloadOutcome.Failed, failed.Outcome);
            Assert.Equal(7, failed.Line);
            Assert.Contains("Colour", failed.Message, StringComparison.Ordinal);
            Assert.Single(await session.TreeAsync(window.Id, visual: false, Ct), n => n.Name == "AddButton" && n.Id == newButton.Id);
            Assert.Equal(LiveReloadOutcome.NotApplicable, (await session.ReloadAsync("-", "-", "-", false, "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\" />", Ct)).Outcome);
            var other = await session.ReloadAsync("-", "-", "-", false, changed.Replace("Contoso.Fake.TodoPage", "Contoso.Fake.NoSuchPage", StringComparison.Ordinal), Ct);
            Assert.Equal(LiveReloadOutcome.Failed, other.Outcome);

            // What MAUI apps don't have yet says so.
            var styles = await Assert.ThrowsAsync<PreviewerException>(() => session.StylesAsync(entry.Id, Ct));
            Assert.Contains("MAUI", styles.Message, StringComparison.Ordinal);
        }
        finally
        {
            ProcessTree.Kill(app);
            await app.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            lock (appOutput)
            {
                output.WriteLine(appOutput.ToString());
            }
        }
    }
}
