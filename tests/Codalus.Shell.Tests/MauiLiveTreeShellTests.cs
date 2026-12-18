using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Codalus.Platform;
using Codalus.Projects.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell.Tests;

/// <summary>
/// M72b (ADR 0135) in the headless shell, on every OS: a MAUI app's run gets MAUI's live agent and a live session (the
/// plan of a MAUI project, through <see cref="RunService.ProgramPlan"/>); the app (the stand-in MAUI app on Avalonia's
/// backend, its page's XAML in samples/Maui's library) fills the Live Visual Tree, Go to XAML selects the element's tag
/// in the page's XAML, and a saved edit of that XAML reaches the running page.
/// </summary>
public sealed class MauiLiveTreeShellTests
{
    private static string FakeApp => Path.Combine(ShellFixture.RepoRoot, "tests", "Codalus.MauiApp.Fake", "bin", ShellFixture.Configuration,
        Codalus.Tests.RepoBuild.TargetFramework, "codalus-fake-mauiapp.dll");

    [AvaloniaFact]
    public async Task A_running_maui_app_fills_the_live_tree_goes_to_its_xaml_and_takes_a_saved_edit()
    {
        Assert.True(File.Exists(FakeApp), "Build the solution first: " + FakeApp);
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Maui");

        // The running page's XAML, in the library as an app's page would be (its x:Class is the running page's).
        var pageXaml = Path.Combine(folder, "MauiViews", "Views", "LivePage.xaml");
        File.Copy(Path.Combine(Path.GetDirectoryName(FakeApp)!, "TodoPage.xaml"), pageXaml);
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Maui.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 240);

        // The run's plan, as RunService makes it for a MAUI project, gets the agent and a new live session.
        var project = Path.Combine(folder, "MauiViews", "MauiViews.csproj");
        var info = new RunInfo(project, Codalus.Tests.RepoBuild.TargetFramework, "Exe", FakeApp, "dotnet", null, Path.GetDirectoryName(FakeApp), null);
        var plan = f.Shell.Runs.ProgramPlan!(info, new LaunchPlan("dotnet", FakeApp, Path.GetDirectoryName(FakeApp)!, new Dictionary<string, string>(), null));
        Assert.EndsWith(PreviewService.MauiLiveAgentFileName, plan.Environment["DOTNET_STARTUP_HOOKS"], StringComparison.Ordinal);
        Assert.DoesNotContain("ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO", plan.Environment.Keys); // WPF's

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = plan.WorkingDirectory };
        start.ArgumentList.Add(FakeApp);
        foreach (var (name, value) in plan.Environment)
        {
            start.Environment[name] = value;
        }

        var appOutput = new System.Text.StringBuilder();
        using var app = Process.Start(start)!;
        app.OutputDataReceived += (_, e) => { lock (appOutput) { appOutput.AppendLine(e.Data); } };
        app.ErrorDataReceived += (_, e) => { lock (appOutput) { appOutput.AppendLine(e.Data); } };
        app.BeginOutputReadLine();
        app.BeginErrorReadLine();
        string AppOutput()
        {
            lock (appOutput)
            {
                return appOutput.ToString();
            }
        }

        try
        {
            await ShellFixture.PumpUntil(() => f.Shell.Live is { IsConnected: true }, seconds: 60, () => "The agent didn't connect:\n" + AppOutput());
            var tree = f.Shell.LiveTree;
            await ShellFixture.PumpUntil(() => tree.Roots.Count > 0 && tree.Roots[0].SelfAndDescendants().Any(n => n.Name == "NewItem"), seconds: 60,
                () => "The tree stayed empty: " + tree.Message + "\n" + AppOutput());
            var window = tree.Roots[0];
            Assert.Equal("Window", window.Type);
            Assert.Contains(window.SelfAndDescendants(), n => n.Type == "TodoPage");

            // MAUI's failed binding, an Error List warning at the page's {Binding Missing}.
            var errors = f.Shell.ErrorList;
            await ShellFixture.PumpUntil(() => errors.LiveRows(ErrorListViewModel.BindingSource).Any(r => r.Description.Contains("Missing", StringComparison.Ordinal)), seconds: 60,
                describe: () => string.Join("; ", errors.LiveRows(ErrorListViewModel.BindingSource).Select(r => r.Description)) + "\n" + AppOutput());
            var binding = errors.LiveRows(ErrorListViewModel.BindingSource).First(r => r.Description.Contains("Missing", StringComparison.Ordinal));
            Assert.Equal(("warning", ShellHost.BindingFailureCode), (binding.Icon, binding.Code));
            Assert.Equal(Path.GetFullPath(pageXaml), Path.GetFullPath(binding.Path));
            Assert.Contains("{Binding Missing}", (await File.ReadAllTextAsync(pageXaml)).Split('\n')[binding.Line - 1], StringComparison.Ordinal);

            // Go to XAML: the page's XAML file (its x:Class), the entry's start tag.
            await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: Codalus.LanguageServices.Protocol.WorkspaceStates.Ready }, seconds: 300);
            var entry = window.SelfAndDescendants().First(n => n.Name == "NewItem");
            await f.Shell.GoToXamlAsync(entry);
            var editor = f.Shell.ActiveEditor;
            Assert.NotNull(editor);
            Assert.Equal(Path.GetFullPath(pageXaml), Path.GetFullPath(editor.Model.Path));
            Assert.StartsWith("<Entry x:Name=\"NewItem\"", editor.Controller!.Editor.SelectedText, StringComparison.Ordinal);

            // A saved edit of the page's XAML reaches the running page (MAUI's dialect: no Avalonia compiler involved).
            await File.WriteAllTextAsync(pageXaml, (await File.ReadAllTextAsync(pageXaml)).Replace("Text=\"Add\"", "Text=\"Add it\"", StringComparison.Ordinal));
            var result = await f.Shell.ApplyXamlAsync(f.Shell.Live!, pageXaml);
            Assert.True(result is { Outcome: LiveReloadOutcome.Applied, Count: 1 }, $"{result?.Outcome} {result?.Count} {result?.Message}");
            var session = f.Shell.Live!;
            var nodes = await session.TreeAsync(window.Id, visual: false, ShellFixture.RequestTimeout());
            var button = Assert.Single(nodes, n => n.Name == "AddButton");
            Assert.Equal("Add it", (await session.PropertiesAsync(button.Id, ShellFixture.RequestTimeout())).Single(p => p.Name == "Text").Value);
        }
        finally
        {
            ProcessTree.Kill(app);
            await app.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        }
    }
}
