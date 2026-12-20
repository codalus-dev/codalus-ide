using System.Runtime.InteropServices;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Sdks;

namespace Codalus.Shell;

/// <summary>
/// A local project's .NET runtime, before each start (<see cref="RunService.CheckProjectRuntime"/>): the frameworks its
/// <c>runtimeconfig.json</c> asks for against the .NET folder it will run from, and when one is missing an offer to
/// install it in the .NET SDK manager, after which the start runs again, as the WSL launch profile's offer does.
/// </summary>
public sealed partial class ShellHost
{
    private Workbench.Notifications.Notification? _projectRuntimeNotification;

    /// <summary>Run and Debug share the adjusted launch plan. Check it without redirecting it to the IDE's own .NET.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "Only checks the user's launch plan. No process is started.")]
    private async Task CheckProjectRuntimeAsync(RunInfo info, LaunchPlan plan, CancellationToken cancellationToken)
    {
        if (IsRemotePath(info.Path))
        {
            return;
        }

        var result = await Task.Run(() =>
        {
            // An app host's architecture picks its .NET folder (an x86 app on x64 Windows reads DOTNET_ROOT_X86): when
            // the file doesn't say, the check can't tell which folder, and the start goes ahead.
            if (LaunchArchitecture(plan) is not { } architecture)
            {
                return null;
            }

            return HostRuntimeCheck.Check(new ProcessLaunchInfo(plan.FileName, plan.SplitArguments())
            {
                Environment = plan.Environment,
                WorkingDirectory = plan.WorkingDirectory,
            }, new DotnetRootResolver { Architecture = architecture });
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // Leave unknown hosts, self-contained apps and frameworks the manager can't install to the normal launch.
        var missing = result?.Missing.Where(m => DotnetFrameworks.All.Contains(m.Reference.Name, StringComparer.Ordinal)
            && (m.Reference.Name != DotnetFrameworks.WindowsDesktop || OperatingSystem.IsWindows())).ToList();
        if (result is null || missing is not { Count: > 0 })
        {
            return;
        }

        var message = ProjectRuntimeMessage(Path.GetFileNameWithoutExtension(info.Path), result.DotnetRoot, missing);
        OfferProjectRuntime(info.Path, message, OfferedRuntime(missing).Reference, result.DotnetRoot);
        throw new RunNotStartedException(message);
    }

    /// <summary>
    /// The architecture a launch runs as: its executable's (an app host, or the <c>dotnet</c> it names by path), the x64
    /// one where the IDE chose it, the machine's for a <c>dotnet</c> on the <c>PATH</c>; null when it can't be told.
    /// </summary>
    internal static Architecture? LaunchArchitecture(LaunchPlan plan) =>
        Path.IsPathRooted(plan.FileName)
            ? ExecutableArchitecture.Read(plan.FileName) ?? (plan.RunsAsX64 ? Architecture.X64 : null)
            : plan.RunsAsX64 ? Architecture.X64 : RuntimeInformation.OSArchitecture;

    /// <summary>
    /// The one install that brings the most: the ASP.NET Core and Windows Desktop runtimes include the .NET Runtime, so a
    /// web app that needs both is one install.
    /// </summary>
    internal static FrameworkResolution OfferedRuntime(IReadOnlyList<FrameworkResolution> missing) =>
        missing.FirstOrDefault(m => m.Reference.Name != DotnetFrameworks.NetCore) ?? missing[0];

    /// <summary>What's missing, with what the folder has instead, by the names the manager shows.</summary>
    internal static string ProjectRuntimeMessage(string name, string root, IReadOnlyList<FrameworkResolution> missing)
    {
        static string Title(FrameworkResolution m) => $"{DotnetFrameworks.Title(m.Reference.Name)} {m.Reference.Version.Text}";
        static string Found(FrameworkResolution m) => m.Installed.Count == 0 ? Localizer.Get("msg.setup.foundNone", "none") : FrameworkResolver.Describe(m.Installed);
        if (missing.Count == 1)
        {
            return Localizer.Format("msg.sdks.projectRuntimeMissing", "{0} needs {1}, which isn't installed in {2} (found: {3}).", name, Title(missing[0]), root, Found(missing[0]));
        }

        return Localizer.Format("msg.sdks.projectRuntimesMissing", "{0} needs {1}, which aren't installed in {2} (found: {3}).", name,
            string.Join(", ", missing.Select(Title)), root, string.Join("; ", missing.Select(m => $"{DotnetFrameworks.Title(m.Reference.Name)} {Found(m)}")));
    }

    /// <summary>
    /// Says why the project can't start, with Install runtime…: one notification while it shows (a second start replaces
    /// it). Installing it starts the project again, debugged or not as it was, when a Start (F5, Ctrl+F5) asked.
    /// </summary>
    private void OfferProjectRuntime(string project, string message, FrameworkReference reference, string root)
    {
        var install = Localizer.Get("msg.sdks.installRuntime", "Install runtime…");
        var launch = Volatile.Read(ref _launch);

        // A launch configuration (folder mode) or a set of startup projects starts again as the user started it.
        var again = launch is null ? null : new StartAgain(launch.Argument ?? (launch.FromLaunchConfiguration ? null : project), launch.Debug);
        Workbench.Notifications.Notification notification;
        Workbench.Notifications.Notification? stale;
        lock (_offerGate)
        {
            stale = _projectRuntimeNotification is { Result.IsCompleted: false } showing ? showing : null;
            notification = _projectRuntimeNotification = Workbench.Notifications.Warning(message, install);
        }

        if (stale is not null)
        {
            Workbench.Notifications.Dismiss(stale);
        }

        _ = notification.Result.ContinueWith(
            t =>
            {
                if (t.Result == install)
                {
                    var request = new SdkRequest(null, null, message, ReloadSolution: false)
                    {
                        Runtime = (reference, root),
                        AfterInstall = installed => StartAgainAfterRuntimeInstallAsync(project, again, installed),
                    };
                    Ui.Post(() => _ = ShowRequestedDotnetAsync(request));
                }
            },
            TaskScheduler.Default);
    }

    /// <summary>What a Start that waited for a runtime starts again: its project or launch configuration (null), and F5 or Ctrl+F5.</summary>
    private sealed record StartAgain(string? Argument, bool Debug);

    /// <summary>
    /// The start that waited for the runtime, again. A start that isn't F5 or Ctrl+F5 (profiling, one framework of a
    /// Windows app), one under way, or a debug session running now can't take it: the user starts it.
    /// </summary>
    private async Task StartAgainAfterRuntimeInstallAsync(string project, StartAgain? again, string installed)
    {
        var name = Path.GetFileNameWithoutExtension(project);
        if (again is null || IsLaunching || (again.Debug && Debugger.IsActive))
        {
            Workbench.Notifications.Info(Localizer.Format("msg.sdks.runtimeInstalledStart", "{0} is installed. Start {1} again to run it.", installed, name));
            return;
        }

        StatusBar.ShowMessage(Localizer.Format("msg.sdks.runtimeInstalledStarting", "{0} is installed: starting {1}…", installed, name), TimeSpan.FromSeconds(6));
        await (again.Debug ? StartDebuggingAsync(again.Argument) : StartWithoutDebuggingAsync(again.Argument)).ConfigureAwait(true);
    }
}
