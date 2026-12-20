using System.Runtime.InteropServices;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Sdks;

namespace Codalus.Shell;

public sealed partial class ShellHost
{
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
            var roots = new DotnetRootResolver { Architecture = plan.RunsAsX64 ? Architecture.X64 : RuntimeInformation.OSArchitecture };
            return HostRuntimeCheck.Check(new ProcessLaunchInfo(plan.FileName, plan.SplitArguments())
            {
                Environment = plan.Environment,
                WorkingDirectory = plan.WorkingDirectory,
            }, roots);
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // Leave unknown hosts, self-contained apps and frameworks the manager can't install to the normal launch.
        if (result?.Missing.FirstOrDefault(m => DotnetFrameworks.All.Contains(m.Reference.Name, StringComparer.Ordinal)
            && (m.Reference.Name != DotnetFrameworks.WindowsDesktop || OperatingSystem.IsWindows())) is not { } missing)
        {
            return;
        }

        var message = Localizer.Format("msg.sdks.projectRuntimeMissing", "{0} needs {1} {2}, which isn't installed in {3}.",
            Path.GetFileNameWithoutExtension(info.Path), missing.Reference.Name, missing.Reference.Version.Text, result.DotnetRoot);
        var install = Localizer.Get("msg.sdks.installRuntime", "Install runtime…");
        lock (_offerGate)
        {
            if (!Workbench.Notifications.Items.Any(n => n.Message == message && !n.Result.IsCompleted))
            {
                var offer = Workbench.Notifications.Warning(message, install);
                _ = offer.Result.ContinueWith(t =>
                {
                    if (t.Result == install)
                    {
                        var request = new SdkRequest(null, null, message, ReloadSolution: false) { Runtime = (missing.Reference, result.DotnetRoot) };
                        Ui.Post(() => _ = ShowRequestedDotnetAsync(request));
                    }
                }, TaskScheduler.Default);
            }
        }

        throw new RunNotStartedException(message);
    }
}
