using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// The C# (and Visual Basic) projects an open F# file needs (M96, ADR 0153). FsAutoComplete reads them from their built
/// assemblies and reports their types as not defined while those are missing, as after a fresh clone: each is built in
/// the background, once while the solution is open (setting <c>fsharp.buildReferences</c>). FsAutoComplete looks for the
/// assemblies only when it loads the projects, so it starts again once a missing one is there, whoever built it.
/// </summary>
public sealed partial class ShellHost
{
    public const string FSharpBuildReferencesSetting = "fsharp.buildReferences";

    /// <summary>Referenced projects whose assembly wasn't there when last looked: the project and its assembly.</summary>
    private readonly Dictionary<string, string> _fsharpMissing = new(SolutionService.PathComparer);

    /// <summary>Projects built (or tried) for F# since the solution opened.</summary>
    private readonly HashSet<string> _fsharpBuilt = new(SolutionService.PathComparer);

    private UiDebouncer _fsharpReferenceCheck = null!;
    private bool _fsharpReferencesChecking;
    private bool _fsharpReferencesAsked;
    private int _waitingForBackgroundBuild;

    private void InitializeFSharpReferences()
    {
        _fsharpReferenceCheck = Debouncer(() => _ = CheckFSharpReferencesAsync(), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));
        Solutions.ProjectChanged += (_, _) => _fsharpReferenceCheck.Request();
        Solutions.ProgressChanged += (_, progress) =>
        {
            if (progress.Completed)
            {
                _fsharpReferenceCheck.Request();
            }
        };
        Builds.Finished += (_, _) => _fsharpReferenceCheck.Request();
    }

    private void ForgetFSharpReferences()
    {
        _fsharpMissing.Clear();
        _fsharpBuilt.Clear();
    }

    private async Task CheckFSharpReferencesAsync()
    {
        if (_fsharpReferencesChecking)
        {
            _fsharpReferencesAsked = true;
            return;
        }

        if (Builds.IsBuilding || IsFSharpOff || !FSharp.HasInstallMarkers || Solutions is not { Solution: { Trusted: true } solution, Progress.Completed: true })
        {
            return; // a build that ends, or a project that changes, asks again
        }

        var needed = Editors.Select(e => e.Model).Where(m => m.LanguageId == FSharpLanguageId).Select(m => ErrorListViewModel.ProjectOf(Solutions.Projects.Values, m.Path)?.Path).OfType<string>().Distinct(SolutionService.PathComparer)
            .SelectMany(p => Codalus.Workbench.FSharp.FSharpReferences.ReadFromAssemblies(p, Solutions.Projects)).Distinct(SolutionService.PathComparer).ToList();
        if (needed.Count == 0)
        {
            return;
        }

        _fsharpReferencesChecking = true;
        try
        {
            if (_fsharpMissing.Values.Any(File.Exists))
            {
                await StartFSharpWithReferencesAsync().ConfigureAwait(true);
            }

            foreach (var project in needed)
            {
                if (_fsharpBuilt.Contains(project) || !Solutions.Projects.TryGetValue(project, out var info) || info is not { State: ProjectStates.Loaded, Restored: true })
                {
                    continue;
                }

                if ((await Solutions.GetRunInfoAsync(project, CancellationToken.None).ConfigureAwait(true)).TargetPath is not { } assembly || File.Exists(assembly))
                {
                    continue;
                }

                _fsharpMissing[project] = assembly;
                if (!Workbench.Settings.GetBoolean(FSharpBuildReferencesSetting, true) || (Remote is null && !OperatingSystem.IsWindows() && WindowsDesktopProjects.BuildsOnlyOnWindows(info)))
                {
                    continue;
                }

                if (Builds.IsBuilding || _waitingForBackgroundBuild > 0 || !ReferenceEquals(Solutions.Solution, solution))
                {
                    return; // the user's own build comes first
                }

                _fsharpBuilt.Add(project);
                LanguageLog.AppendLine($"[fsharp] {info.Name} isn't built, and FsAutoComplete reads it from its assembly: building it.");
                var result = await Builds.BuildAsync(new BuildRequest(BuildTargets.Build, project) { Background = true }, CancellationToken.None).ConfigureAwait(true);
                LanguageLog.AppendLine(result.Succeeded ? $"[fsharp] {info.Name} is built." : $"[fsharp] {info.Name} didn't build: its types stay undefined in F# until it does (see Output → Build).");
            }

            if (_fsharpMissing.Values.Any(File.Exists))
            {
                await StartFSharpWithReferencesAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            LanguageLog.AppendLine("[fsharp] The C# projects F# needs couldn't be checked: " + ex.Message);
        }
        finally
        {
            _fsharpReferencesChecking = false;
            if (_fsharpReferencesAsked)
            {
                _fsharpReferencesAsked = false;
                _fsharpReferenceCheck.Request();
            }
        }
    }

    private async Task StartFSharpWithReferencesAsync()
    {
        foreach (var project in _fsharpMissing.Where(m => File.Exists(m.Value)).Select(m => m.Key).ToList())
        {
            _fsharpMissing.Remove(project);
        }

        if (Languages.RunningClient(FSharpLanguageId) is not null)
        {
            LanguageLog.AppendLine("[fsharp] FsAutoComplete starts again to read the projects built since it loaded the solution.");
            await Languages.RestartAsync(FSharpLanguageId).ConfigureAwait(true);
        }
    }

    /// <summary>Waits for a build the IDE started by itself (a C# project F# needs), so that the user's own runs after it.</summary>
    private async Task WaitForBackgroundBuildAsync()
    {
        _waitingForBackgroundBuild++;
        try
        {
            while (Builds.Current is { Background: true })
            {
                await Task.Delay(100).ConfigureAwait(true);
            }
        }
        finally
        {
            _waitingForBackgroundBuild--;
        }
    }
}
