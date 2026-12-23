using Codalus.Shell.ViewModels;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Context;
using Codalus.Workbench.Menus;
using Codalus.Workbench.Settings;
using Codalus.Workbench.ToolWindows;
using Codalus.Workbench.Tunnels;

namespace Codalus.Shell;

/// <summary>Public tunnels (M102, ADR 0148): the Tunnels window, New Tunnel and the tools' settings.</summary>
internal static partial class BuiltIns
{
    public static IReadOnlyList<SettingDescriptor> TunnelSettings() =>
    [
        SettingDescriptor.Create(Cloudflared.ToolSetting, "\"\"", SettingType.String, ContributionSource.Shell) with
        {
            Title = "cloudflared",
            Category = "Tunnels",
            Description = "The cloudflared that opens tunnels through Cloudflare, with its arguments if it needs any. Empty: cloudflared on the search path. It needs no account.",
        },
        SettingDescriptor.Create(Ngrok.ToolSetting, "\"\"", SettingType.String, ContributionSource.Shell) with
        {
            Title = "ngrok",
            Category = "Tunnels",
            Description = "The ngrok that opens tunnels through ngrok, with its arguments if it needs any. Empty: ngrok on the search path. It uses the account its own configuration has.",
        },
    ];

    public static ToolWindowDescriptor TunnelsToolWindow() =>
        new(TunnelsViewModel.ToolWindowId, "Tunnels", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "cloud" };

    public static void RegisterTunnelCommands(ShellHost shell)
    {
        var commands = shell.Workbench.Commands;
        commands.Register(new CommandDescriptor("tunnels.show", "Tunnels", ContributionSource.Shell) { Category = "Tunnels" }, async (_, _) =>
        {
            await Infrastructure.Ui.RunAsync(shell.ShowTunnels).ConfigureAwait(false);
            return null;
        });
        commands.Register(new CommandDescriptor("tunnels.create", "New Tunnel…", ContributionSource.Shell) { Category = "Tunnels", Enablement = WhenClause.Parse("solutionOpen") }, async (_, _) =>
        {
            await Infrastructure.Ui.RunAsync(shell.CreateTunnelAsync).ConfigureAwait(false);
            return null;
        });
    }

    public static void RegisterTunnelMenus(MenuRegistry menus) =>
        // With the debugger's windows, next to the runs that use it: Other Windows is full.
        menus.Add([new MenuItemRule(DebugWindowsMenu, "tunnels.show", ContributionSource.Shell) { Group = "windows", Order = AlphabeticalOrder("Tunnels") }]);
}
