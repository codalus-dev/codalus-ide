using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;
using Codalus.Workbench.StatusBar;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// Continuous testing (M74a, ADR 0138): with <c>testing.continuous</c> on, a save runs the tests its edits reach, found by
/// the C# language host's call graph (<see cref="ContinuousTesting"/>). The status bar says what it's doing and how its
/// last run went; the Test Explorer shows the results as for any run.
/// </summary>
public sealed partial class ShellHost
{
    public const string ContinuousTestingSetting = "testing.continuous";
    public const string ContinuousUnboundedSetting = "testing.continuousUnboundedEdits";

    private const string ContinuousStatusItem = "codalus.continuousTests";

    public ContinuousTesting ContinuousTests { get; private set; } = null!;

    private void InitializeContinuousTesting()
    {
        ContinuousTests = new ContinuousTesting(
            Tests,
            async (changes, cancellationToken) => Languages.RunningClient(CSharpLanguageId) is { } client
                ? await client.ImpactedTestsAsync(changes, cancellationToken).ConfigureAwait(false)
                : null,
            UnboundedTestProjects)
        {
            Blocked = ContinuousTestingBlocked,
        };
        ContinuousTests.Changed += (_, _) => Ui.Post(() =>
        {
            UpdateContinuousStatus();
            TestExplorer.OnContinuousChanged();
        });
        Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(ContinuousTestingSetting))
            {
                Ui.Post(ApplyContinuousTestingSetting);
            }
        };
        ApplyContinuousTestingSetting();
    }

    private void ApplyContinuousTestingSetting()
    {
        var enabled = Workbench.Settings.GetBoolean(ContinuousTestingSetting, false);
        if (enabled == ContinuousTests.IsEnabled)
        {
            return;
        }

        if (enabled)
        {
            // The open files' saved texts are the first baselines: an edit made before turning it on is tested at its save.
            foreach (var model in _models.Values.Where(m => !m.IsReadOnly && !m.IsLarge).ToList())
            {
                var path = model.Path;
                var text = model.IsModified ? null : model.Text.Text;
                _ = Task.Run(() =>
                {
                    try
                    {
                        ContinuousTests.Opened(path, text ?? File.ReadAllText(path));
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                });
            }
        }

        ContinuousTests.IsEnabled = enabled;
        Workbench.Context.Set("continuousTesting", enabled);
        if (enabled && Solutions.Projects.Values.Any(p => p.IsTestProject))
        {
            // Otherwise the first test project does. Done at startup, with the setting on already, it came before the
            // plugins were known, started none, and wasn't done again.
            ActivateTestProviders();
        }
    }

    /// <summary>Turns continuous testing on or off (<c>testing.toggleContinuous</c>): the user setting.</summary>
    public Task ToggleContinuousTestingAsync() =>
        Workbench.Settings.SetAsync(ContinuousTestingSetting, System.Text.Json.JsonElement.Parse(ContinuousTests.IsEnabled ? "false" : "true"), Codalus.Workbench.Settings.SettingScope.User, CancellationToken.None);

    /// <summary>A file opened in an editor: its text is the baseline of its first save's changes.</summary>
    private void OnOpenedForContinuousTesting(CodeDocument model)
    {
        if (ContinuousTests.IsEnabled && !model.IsReadOnly && !model.IsLarge)
        {
            ContinuousTests.Opened(model.Path, model.Text.Text);
        }
    }

    private void OnSavedForContinuousTesting(CodeDocument model)
    {
        if (!model.IsLarge && Solutions.Solution is not null)
        {
            ContinuousTests.Saved(model.Path, model.Text.Text);
        }
    }

    /// <summary>What an edit the analysis can't bound runs (<c>testing.continuousUnboundedEdits</c>).</summary>
    private IReadOnlyList<string> UnboundedTestProjects(string path)
    {
        var projects = Solutions.Projects.Values.ToList();
        return Workbench.Settings.GetString(ContinuousUnboundedSetting, "projectTests") switch
        {
            "skip" => [],
            "all" => [.. projects.Where(p => p.IsTestProject).Select(p => p.Path)],
            _ => ContinuousTesting.TestProjectsOf(projects, path),
        };
    }

    /// <summary>Why a continuous run waits: an untrusted folder, projects still loading, the user's build or test run, a debug session.</summary>
    private string? ContinuousTestingBlocked()
    {
        if (Solutions.Solution is not { Trusted: true })
        {
            return Localizer.Get("msg.continuousTesting.waitingForTrust", "Tests run only in trusted folders");
        }

        // The Test Explorer lists a restored project's tests seconds before the language host has its packages.
        if (Solutions.RestoreState == "running" || Languages.HasProjectsToSend)
        {
            return Localizer.Get("msg.continuousTesting.waitingForProjects", "Waiting for the projects to load");
        }

        if (Debugger.IsActive)
        {
            return Localizer.Get("msg.continuousTesting.waitingForDebugging", "Waiting for the debug session to end");
        }

        if (Builds.IsBuilding)
        {
            return Localizer.Get("msg.continuousTesting.waitingForBuild", "Waiting for the build to end");
        }

        return Tests.IsRunning ? Localizer.Get("msg.continuousTesting.waitingForTests", "Waiting for the test run to end") : null;
    }

    /// <summary>The user starts a run: a continuous run under way makes way for it (its edits are tested at the next save).</summary>
    private async Task MakeWayForTestRunAsync()
    {
        if (ContinuousTests.State is not (ContinuousTestingState.Running or ContinuousTestingState.Analyzing))
        {
            return;
        }

        ContinuousTests.CancelRun();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Tests.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100).ConfigureAwait(true);
        }
    }

    private void UpdateContinuousStatus()
    {
        if (!ContinuousTests.IsEnabled)
        {
            Workbench.StatusBar.Remove(ContinuousStatusItem);
            return;
        }

        var last = ContinuousTests.LastRun;
        var (text, tooltip) = ContinuousTests.State switch
        {
            ContinuousTestingState.Waiting when ContinuousTests.WaitingFor is { } reason =>
                (Localizer.Get("msg.continuousTesting.waiting", "Continuous testing: waiting"), reason),
            ContinuousTestingState.Waiting or ContinuousTestingState.Analyzing =>
                (Localizer.Get("msg.continuousTesting.analyzing", "Continuous testing: finding the tests…"), Localizer.Get("msg.continuousTesting.analyzingTip", "Finding the tests the saved edits reach")),
            ContinuousTestingState.Running =>
                (Localizer.Get("msg.continuousTesting.running", "Continuous testing: running…"), Localizer.Get("msg.continuousTesting.runningTip", "Running the tests the saved edits reach")),
            _ when ContinuousTests.Skipped == ContinuousSkip.NoTestReached =>
                (Localizer.Get("msg.continuousTesting.noTests", "Continuous testing: no test reached"), Localizer.Get("msg.continuousTesting.noTestsTip", "No test reaches the last saved edits.")),
            _ when ContinuousTests.Skipped == ContinuousSkip.NoController =>
                (Localizer.Get("msg.continuousTesting.noController", "Continuous testing: no test runner"), Localizer.Get("msg.continuousTesting.noControllerTip", "No test runner can run the tests the saved edits reach.")),
            _ when last is not null =>
                (last.Failed > 0
                    ? "✗ " + Localizer.Format("msg.continuousTesting.failed", "Continuous testing: {0} failed, {1} passed", last.Failed, last.Passed)
                    : "✓ " + Localizer.Format("msg.continuousTesting.passed", "Continuous testing: {0} passed", last.Passed),
                 DescribeContinuousRun(last)),
            _ => (Localizer.Get("msg.continuousTesting.on", "Continuous testing: on"), Localizer.Get("msg.continuousTesting.onTip", "Saving a C# file runs the tests its edits reach.")),
        };
        Workbench.StatusBar.Set(new StatusBarItem(ContinuousStatusItem, text, StatusBarAlignment.Left, 41, "shell")
        {
            Tooltip = tooltip + "\n" + Localizer.Get("msg.continuousTesting.clickToOpen", "Click to open the Test Explorer."),
            Command = BuiltIns.ViewCommandPrefix + TestExplorerViewModel.ToolWindowId,
        });
    }

    private static string DescribeContinuousRun(ContinuousRun run)
    {
        var at = run.At.ToLocalTime().ToString("T", System.Globalization.CultureInfo.CurrentCulture);
        if (run.Projects.Count == 0)
        {
            return Localizer.Format("msg.continuousTesting.ranReached", "At {0}: ran the tests the saved edits reach.", at);
        }

        var projects = string.Join(", ", run.Projects.Select(Path.GetFileNameWithoutExtension));
        var files = string.Join(", ", run.Unbounded.Select(Path.GetFileName));
        return run.Why is { } why
            ? Localizer.Format("msg.continuousTesting.ranProjectsWhy", "At {0}: ran the tests of {1}, as the analysis can't bound the edits of {2} ({3}).", at, projects, files, why)
            : Localizer.Format("msg.continuousTesting.ranProjects", "At {0}: ran the tests of {1}, as the edits of {2} aren't in C# code the analysis can follow.", at, projects, files);
    }
}
