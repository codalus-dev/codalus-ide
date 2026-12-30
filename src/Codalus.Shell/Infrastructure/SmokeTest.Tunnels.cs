using System.Text.Json;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Settings;
using Codalus.Workbench.Tunnels;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// M102a's smoke step: public tunnels (ADR 0148) in the app as it ships, on the tests' stand-in cloudflared
/// (tests/Codalus.Cloudflared.Fake), built from the repository by the step and run by <c>dotnet</c>: no tunnel is opened
/// for real. Reading cloudflared's JSON log and the window's compiled bindings run Native AOT here.
/// </summary>
internal sealed partial class SmokeTest
{
    private async Task TunnelsStepAsync()
    {
        var cloudflared = await BuildStandInAsync("cloudflared", "Codalus.Cloudflared.Fake").ConfigureAwait(true);
        var folder = Path.Combine(Work, "cloudflared");
        Directory.CreateDirectory(folder);
        var settings = shell.Workbench.Settings;
        var vm = shell.TunnelsWindow;
        shell.Tunnels.Environment["CODALUS_FAKE_CLOUDFLARED"] = folder;
        var resolves = shell.Tunnels.Resolves;
        shell.Tunnels.Resolves = (_, _) => Task.FromResult<bool?>(true); // the stand-in's name is in no DNS
        try
        {
            await settings.SetAsync(Cloudflared.ToolSetting, "dotnet \"" + cloudflared + "\"", SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Run("tunnels.show");
            await WaitAsync(() => window.GetVisualDescendants().OfType<TunnelsView>().Any(), "the Tunnels window opens").ConfigureAwait(true);
            Check(vm.IsEmpty && vm.CanCreate, $"a trusted solution without tunnels offers to create one ({vm.Status})");

            // Nobody is let in by default: Create waits for a choice.
            shell.Run("tunnels.create");
            await WaitAsync(() => shell.Dialogs.IsOpen && shell.Dialogs.HasAlternatives, "New Tunnel asks for a name and the service").ConfigureAwait(true);
            DialogButton("Next").Command.Execute(null);
            await WaitAsync(() => shell.Dialogs.IsOpen && shell.Dialogs.Alternatives.Any(a => a.Id == "anyone"), "New Tunnel asks who can open it").ConfigureAwait(true);
            var create = DialogButton("Create");
            Check(shell.Dialogs.Alternatives.All(a => !a.IsSelected) && !create.Command.CanExecute(null), "nothing is picked, and Create waits for it");
            await SettleAsync().ConfigureAwait(true);
            Screenshot("smoke-test-tunnels-new.png");
            shell.Dialogs.Alternatives.Single(a => a.Id == "anyone").IsSelected = true;
            Check(create.Command.CanExecute(null), "a choice enables Create");
            create.Command.Execute(null);
            await WaitAsync(() => shell.ActiveTunnel is not null && vm.Rows.Count == 1, "the tunnel is created and used by the next start").ConfigureAwait(true);

            // A typed port, as a container's.
            vm.Selected = vm.Rows[0];
            var exposing = vm.ExposeAsync();
            await WaitAsync(() => shell.Dialogs.IsOpen, "Expose a Port asks for the port").ConfigureAwait(true);
            shell.Dialogs.InputText = "8080";
            DialogButton("Expose").Command.Execute(null);
            await exposing.WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(true);
            await WaitAsync(() => vm.Rows.Any(r => r.IsReady && r.Detail.StartsWith("https://", StringComparison.Ordinal)), () => $"the port has a public URL ({vm.Status})").ConfigureAwait(true);
            await SettleAsync().ConfigureAwait(true);
            await WebsiteScreenshotAsync("smoke-test-tunnels.png", TunnelsViewModel.ToolWindowId, wide: true).ConfigureAwait(true);

            shell.Tunnels.CloseAll();
            await WaitAsync(() => vm.Rows.Count == 1, "a closed tunnel leaves the window").ConfigureAwait(true);
        }
        finally
        {
            shell.Tunnels.CloseAll();
            foreach (var tunnel in shell.TunnelDefinitions)
            {
                var deleting = shell.DeleteTunnelAsync(tunnel);
                await WaitAsync(() => shell.Dialogs.IsOpen, "deleting a tunnel asks").ConfigureAwait(true);
                DialogButton("Delete").Command.Execute(null);
                await deleting.ConfigureAwait(true);
            }

            shell.Tunnels.Environment.Clear();
            shell.Tunnels.Resolves = resolves;
            await settings.SetAsync(Cloudflared.ToolSetting, (JsonElement?)null, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
            shell.Layout.CloseToolWindow(TunnelsViewModel.ToolWindowId);
        }
    }

    /// <summary>The open dialog's button by its label: the first one is Cancel on macOS (<see cref="DialogViewModel.Order"/>; run 51578797138).</summary>
    private DialogButtonViewModel DialogButton(string label) => shell.Dialogs.Buttons.Single(b => b.Label == label);
}
