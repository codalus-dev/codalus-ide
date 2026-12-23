using Codalus.Debugging;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Debugging;
using Codalus.Workbench.Godot;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// A Godot game's GdUnit4 and GUT tests in the Test Explorer (M77c, ADR 0141): the GDScript host finds the suites
/// (<c>codalus/godotTests</c>), headless Godot runs them with the framework's own runner, and the JUnit XML it writes
/// gives the results. Debug runs the same runner under GDScript's debugger, joined by the .NET debugger in a C# game.
/// </summary>
public sealed partial class ShellHost
{
    private GodotTestController? _godotTests;
    private CancellationTokenSource? _godotTestsRefresh;

    /// <summary>The Godot test controller, made with the first Godot workspace.</summary>
    internal GodotTestController GodotTests => _godotTests ??= new GodotTestController(Tests, DiscoverGodotTestsAsync, RunGodotTestsAsync);

    /// <summary>
    /// Looks for the workspace's Godot tests again after <paramref name="delay"/> (a save, the GDScript host's start);
    /// a newer call supersedes it. A workspace that isn't a Godot game clears them.
    /// </summary>
    private void RefreshGodotTests(TimeSpan delay)
    {
        var cancellation = new CancellationTokenSource();
        Interlocked.Exchange(ref _godotTestsRefresh, cancellation)?.Cancel();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cancellation.Token).ConfigureAwait(false);
                if (!GDScriptHostLaunch.IsGodotWorkspace(Solutions.Solution?.Directory))
                {
                    _godotTests?.Show(new GodotTestsResult([]));
                    return;
                }

                await GodotTests.RefreshAsync(cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or IOException)
            {
                LanguageLog.AppendLine($"GDScript: tests: {ex.Message}");
            }
        });
    }

    /// <summary>A saved GDScript file in a Godot workspace can add, rename or remove tests.</summary>
    private void OnSavedForGodotTests(string path)
    {
        if (GodotProject.IsScript(path) && path.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) && _godotTests is not null)
        {
            RefreshGodotTests(TimeSpan.FromMilliseconds(300));
        }
    }

    private async Task<GodotTestsResult?> DiscoverGodotTestsAsync(CancellationToken cancellationToken) =>
        await Languages.ClientAsync(GDScriptHostLaunch.LanguageId).ConfigureAwait(false) is { } client
            ? await client.GodotTestsAsync(cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Starts one framework's runner: saves, builds the game's C# project when it has one, then Godot headless; under the
    /// debugger for Debug, until the session ends. Its exit code; an <see cref="InvalidOperationException"/> says why it
    /// couldn't start (no Godot, a failed build, a debug session already running), and the run's tests show it.
    /// </summary>
    private async Task<int?> RunGodotTestsAsync(GodotTestRun run, CancellationToken cancellationToken)
    {
        if (!await Ui.RunAsync(() => RequireTrustedSolution(Localizer.Get("msg.godot.runningGamesFeature", "Running Godot games"))).ConfigureAwait(false))
        {
            throw new InvalidOperationException(Localizer.Get("msg.godot.testsNeedTrust", "Trust the folder to run its Godot tests."));
        }

        var root = run.GameDirectory;
        var project = await Ui.RunAsync<Task<string?>>(async () =>
        {
            var project = Solutions.Solution?.Projects.Select(p => p.Path).FirstOrDefault(p => Solutions.Projects.TryGetValue(p, out var info)
                && info.GodotProjectDir is { } dir && SolutionService.PathComparer.Equals(Path.TrimEndingDirectorySeparator(dir), root));
            if (project is not null)
            {
                if (!await BuildBeforeRunAsync(project).ConfigureAwait(true))
                {
                    throw new InvalidOperationException(Localizer.Get("msg.build.theBuildFailedSoTheProgram", "The build failed, so the program was not started."));
                }
            }
            else if (Workbench.Settings.GetBoolean(SaveAllBeforeBuildSetting, true))
            {
                await SaveAllAsync(includeUntitled: false).ConfigureAwait(true); // the GDScript Godot reads from the disk
            }

            return project;
        }).Unwrap().ConfigureAwait(false);

        var plan = await Runs.GodotPlanAsync(root, scene: null, profile: null, csharp: project is not null, cancellationToken).ConfigureAwait(false);
        plan = await Runs.ImportGodotGameAsync(plan, root, cancellationToken).ConfigureAwait(false);
        plan = GodotTestController.PlanFor(plan, run);
        if (!run.Debug)
        {
            run.Output($"> {plan.FileName} {plan.Arguments}\n");
            return await GodotTestController.RunAsync(plan, run.Output, cancellationToken).ConfigureAwait(false);
        }

        await Codalus.Workbench.Components.Workloads.EnsureAsync(Codalus.Workbench.Components.Workloads.Godot, cancellationToken).ConfigureAwait(false);
        var ended = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, int? exitCode) => ended.TrySetResult(exitCode);
        void OnOutput(object? sender, DebugOutput output)
        {
            if (output.Category is "stdout" or "stderr" or "console")
            {
                run.Output(output.Text);
            }
        }

        Debugger.Ended += OnEnded;
        Debugger.Output += OnOutput;
        try
        {
            await Ui.RunAsync(async () =>
            {
                if (Debugger.IsActive)
                {
                    throw new InvalidOperationException(Localizer.Get("msg.debug.aDebugSessionIsAlreadyRunning", "A debug session is already running."));
                }

                ClearDebugLogForNewSession();
                DebugLog.AppendLine($"> {plan.FileName} {plan.Arguments}".TrimEnd());
                Debugger.JustMyCode = Workbench.Settings.GetBoolean(JustMyCodeSetting, true);
                Debugger.StepFiltering = Workbench.Settings.GetBoolean(StepFilteringSetting, true);
                Layout.ShowToolWindow(DebugConsoleViewModel.ToolWindowId, focus: false);
                var name = Localizer.Format("msg.godot.testsSession", "{0} tests", Path.GetFileName(Path.TrimEndingDirectorySeparator(root)));
                await Debugger.LaunchAsync([new DebugLaunch(name, plan) { Project = project }], cancellationToken, joinable: true).ConfigureAwait(true);
            }).ConfigureAwait(false);

            using (cancellationToken.Register(() => _ = Debugger.StopAsync()))
            {
                return await ended.Task.ConfigureAwait(false);
            }
        }
        catch (DapException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        finally
        {
            Debugger.Ended -= OnEnded;
            Debugger.Output -= OnOutput;
        }
    }
}
