using Avalonia.Headless.XUnit;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Settings;
using Codalus.Workbench.StatusBar;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Tests;

/// <summary>Continuous testing in the shell (M74a, ADR 0138), on samples/Testing: a save runs the tests its edits reach.</summary>
public sealed class ContinuousTestingShellTests
{
    [AvaloniaFact]
    public async Task Saving_an_edit_runs_the_tests_it_reaches_and_no_other()
    {
        await using var f = ShellFixture.Create(builtInPlugins: ShellFixture.PluginBin("Codalus.Plugins.DotNetTest"));
        var folder = f.CopySample("Testing");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Testing.slnx"));
        f.Shell.Layout.ShowToolWindow(TestExplorerViewModel.ToolWindowId);
        await ShellFixture.PumpUntil(() => f.Shell.Tests.Read(roots => roots.SingleOrDefault(r => r.Label == "XunitV2Tests")?.Leaves().Any(l => l.Label == "WritesOutput") == true), seconds: 180);

        // The toggle turns the setting on; the status bar says so.
        await f.RunAsync("testing.toggleContinuous");
        await ShellFixture.PumpUntil(() => f.Shell.ContinuousTests.IsEnabled);
        Assert.True(f.Shell.Workbench.Settings.GetBoolean(ShellHost.ContinuousTestingSetting, false));
        Assert.True(f.Shell.TestExplorer.IsContinuous);
        Assert.Contains(f.Shell.Workbench.StatusBar.GetItems(StatusBarAlignment.Left), i => i.Id == "codalus.continuousTests");

        var file = Path.Combine(folder, "tests", "XunitV2Tests", "CalculatorTests.cs");
        var editor = await f.Shell.OpenFileAsync(file, preview: false, null);
        await ShellFixture.PumpUntil(() => editor?.Controller is not null);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: WorkspaceStates.Ready }, seconds: 180);

        // An edit in one test's body: that test runs, and nothing else.
        var text = editor!.Model.Text.Text;
        var offset = text.IndexOf("hello from xunit v2", StringComparison.Ordinal);
        editor.Model.Text.Replace(offset, "hello from xunit v2".Length, "hello again from xunit v2");
        await f.Shell.SaveActiveDocumentAsync();
        await ShellFixture.PumpUntil(
            () => f.Shell.ContinuousTests.LastRun is not null && f.Shell.ContinuousTests.State == ContinuousTestingState.Idle,
            seconds: 300,
            describe: () => $"{f.Shell.ContinuousTests.State} {f.Shell.ContinuousTests.WaitingFor} {f.Shell.ContinuousTests.Skipped}\n" + f.Shell.Workbench.Output.Channels.FirstOrDefault(c => c.Id == "codalus.tests")?.GetText());

        var run = f.Shell.ContinuousTests.LastRun!;
        Assert.Empty(run.Projects);
        Assert.Equal(1, run.Passed);
        Assert.Equal(0, run.Failed);
        var leaves = f.Shell.Tests.Read(roots => roots.Single(r => r.Label == "XunitV2Tests").Leaves().ToDictionary(l => l.Label, l => l.Outcome));
        Assert.Equal(TestOutcome.Passed, leaves["WritesOutput"]);
        Assert.Equal(TestOutcome.None, leaves["Fails"]);
        Assert.Equal(TestOutcome.None, leaves["Adds"]);
        Assert.Contains("1 passed", f.Shell.Workbench.StatusBar.GetItems(StatusBarAlignment.Left).Single(i => i.Id == "codalus.continuousTests").Text, StringComparison.Ordinal);

        // A continuous run isn't the one Repeat Last repeats.
        Assert.False(await f.Shell.Tests.RepeatLastAsync());

        // Off: the status bar item goes.
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.ContinuousTestingSetting, System.Text.Json.JsonElement.Parse("false"), SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => !f.Shell.ContinuousTests.IsEnabled && f.Shell.Workbench.StatusBar.GetItems(StatusBarAlignment.Left).All(i => i.Id != "codalus.continuousTests"));
    }
}
