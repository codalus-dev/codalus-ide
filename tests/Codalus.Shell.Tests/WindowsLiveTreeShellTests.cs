using Avalonia.Headless.XUnit;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell.Tests;

/// <summary>
/// M72c (ADR 0136) in the headless shell on samples/WindowsDesktop: a Windows Forms app gets the Windows live agent
/// (from <c>liveagent/</c> beside the WPF previewer) on Windows and none elsewhere; on Windows, the running app's form
/// and controls are in the Live Visual Tree, and Go to XAML opens the line of <c>InitializeComponent</c> that creates the
/// control, in the form's designer file or in its user control's.
/// </summary>
public sealed class WindowsLiveTreeShellTests
{
    [AvaloniaFact]
    public async Task A_running_windows_forms_app_shows_its_controls_and_goes_to_their_designer_code()
    {
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("WindowsDesktop");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "WinFormsApp.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count >= 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 240);
        var project = Path.Combine(folder, "WinFormsApp", "WinFormsApp.csproj");

        // The agent for Windows Forms apps, beside the WPF previewer; off Windows, none (the app doesn't run there).
        var agent = f.Shell.LiveAgentFor(project);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(agent);
            return;
        }

        Assert.NotNull(agent);
        Assert.Equal(PreviewService.WindowsLiveAgentFileName, Path.GetFileName(agent));
        Assert.Equal("liveagent", Path.GetFileName(Path.GetDirectoryName(agent)));
        Assert.True(File.Exists(agent), agent);

        f.Shell.SetStartupProject(project);
        await f.Shell.StartWithoutDebuggingAsync();
        try
        {
            await ShellFixture.PumpUntil(() => f.Shell.Live is { IsConnected: true }, seconds: 240);
            var tree = f.Shell.LiveTree;
            await ShellFixture.PumpUntil(() => tree.Roots.Count > 0 && tree.Roots[0].SelfAndDescendants().Any(n => n.Name == "incrementButton"), seconds: 120,
                () => "The tree stayed empty: " + tree.Message);
            var form = tree.Roots[0];
            Assert.Equal("MainForm", form.Type);

            // Go to XAML: the form's designer file, the control's line.
            await f.Shell.GoToXamlAsync(form.SelfAndDescendants().First(n => n.Name == "resetButton"));
            await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Controller?.Editor.SelectedText == "resetButton = new Button();", seconds: 60,
                () => f.Shell.ActiveEditor?.Model.Path + ": " + f.Shell.ActiveEditor?.Controller?.Editor.SelectedText);
            Assert.Equal("MainForm.Designer.cs", Path.GetFileName(f.Shell.ActiveEditor!.Model.Path));

            // A user control's own control: the user control's designer file.
            await f.Shell.GoToXamlAsync(form.SelfAndDescendants().First(n => n.Name == "incrementButton"));
            await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Controller?.Editor.SelectedText == "incrementButton = new Button();", seconds: 60,
                () => f.Shell.ActiveEditor?.Model.Path + ": " + f.Shell.ActiveEditor?.Controller?.Editor.SelectedText);
            Assert.Equal("CounterControl.Designer.cs", Path.GetFileName(f.Shell.ActiveEditor!.Model.Path));
        }
        finally
        {
            f.Shell.StopRunning();
            await ShellFixture.PumpUntil(() => f.Shell.Runs.Running.All(p => p.HasExited), seconds: 60);
        }
    }
}
