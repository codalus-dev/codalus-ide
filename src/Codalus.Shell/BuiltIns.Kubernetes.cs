using Codalus.Shell.ViewModels;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Context;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Menus;
using Codalus.Workbench.Settings;
using Codalus.Workbench.ToolWindows;

namespace Codalus.Shell;

/// <summary>Kubernetes (M79a, ADR 0143): the Kubernetes window, Apply to Cluster, Attach Debugger to a Pod (M79c), and their settings.</summary>
internal static partial class BuiltIns
{
    public static IReadOnlyList<SettingDescriptor> KubernetesSettings() =>
    [
        SettingDescriptor.Create(Kubectl.ToolSetting, "\"\"", SettingType.String, ContributionSource.Shell) with
        {
            Title = "kubectl",
            Category = "Kubernetes",
            Description = "The kubectl the Kubernetes window runs, with its arguments if it needs any (such as 'wsl -d Ubuntu --exec kubectl'). Empty: kubectl on the search path. It reads your kubeconfig and signs in as kubectl does.",
        },
        SettingDescriptor.Create(Kubectl.ProductionContextsSetting, "[]", SettingType.StringArray, ContributionSource.Shell) with
        {
            Title = "Production Contexts",
            Category = "Kubernetes",
            Description = "Contexts marked as production: the Kubernetes window shows a red banner for them, and every change to them (from the IDE or an AI agent) asks you to type the context's name first.",
        },
        SettingDescriptor.Create(KubeDebug.ImageSetting, "\"\"", SettingType.String, ContributionSource.Shell) with
        {
            Title = "Debug Image",
            Category = "Kubernetes",
            Description = "The image of the debug container Attach Debugger adds beside a container whose image has no shell or tar (distroless). It needs sh, tar, gzip and chroot (the debugger runs in the app's own files). Empty: " + KubeDebug.DefaultImage + ".",
        },
        SettingDescriptor.Create(KubeRender.HelmSetting, "\"\"", SettingType.String, ContributionSource.Shell) with
        {
            Title = "Helm",
            Category = "Kubernetes",
            Description = "The helm that Render runs for a chart, with its arguments if it needs any. Empty: helm on the search path.",
        },
    ];

    public static ToolWindowDescriptor KubernetesToolWindow() =>
        new(KubernetesViewModel.ToolWindowId, "Kubernetes", ToolWindowLocation.Bottom, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "cube" };

    public static void RegisterKubernetesCommands(ShellHost shell)
    {
        var commands = shell.Workbench.Commands;
        commands.Register(new CommandDescriptor("kubernetes.show", "Kubernetes", ContributionSource.Shell) { Category = "Kubernetes" }, async (_, _) =>
        {
            await Infrastructure.Ui.RunAsync(shell.ShowKubernetesAsync).ConfigureAwait(false);
            return null;
        });
        commands.Register(
            new CommandDescriptor("kubernetes.apply", "Apply to Cluster", ContributionSource.Shell) { Category = "Kubernetes", Enablement = WhenClause.Parse("editorLanguageId == yaml") },
            async (_, _) =>
            {
                await Infrastructure.Ui.RunAsync(shell.ApplyActiveEditorAsync).ConfigureAwait(false);
                return null;
            });

        // Attach Debugger (M79c): to a .NET process in a pod, picked from the Kubernetes window's context.
        commands.Register(
            new CommandDescriptor("kubernetes.attachDebugger", "Attach Debugger to a Pod…", ContributionSource.Shell) { Category = "Kubernetes", Enablement = WhenClause.Parse("!debugActive || debugCanAddProgram") },
            async (_, _) =>
            {
                await Infrastructure.Ui.RunAsync(() => shell.AttachToPodAsync(context: null, pod: null, container: null)).ConfigureAwait(false);
                return null;
            });

        // Render (M79b): a chart or a kustomization into a read-only YAML document; the optional argument is its path.
        commands.Register(
            new CommandDescriptor("kubernetes.render", "Render", ContributionSource.Shell) { Category = "Kubernetes" },
            async (args, _) =>
            {
                var path = args.Count > 0 && args[0].ValueKind == System.Text.Json.JsonValueKind.String ? args[0].GetString() : null;
                await Infrastructure.Ui.RunAsync(() => shell.RenderKubernetesAsync(path)).ConfigureAwait(false);
                return null;
            });
    }

    public static void RegisterKubernetesMenus(MenuRegistry menus)
    {
        var shell = ContributionSource.Shell;
        menus.Add(
        [
            // On the View menu itself, where the classic IDE keeps its server and cloud explorers: Other Windows is full.
            new MenuItemRule(MenuLocations.MenuBar("view"), "kubernetes.show", shell) { Group = "view", Order = 87 },
            new MenuItemRule(MenuLocations.EditorContext, "kubernetes.apply", shell) { Group = "6-kubernetes", Order = 0, When = WhenClause.Parse("editorLanguageId == yaml") },
            new MenuItemRule(Views.SolutionExplorerView.ContextMenuLocation, "kubernetes.render", shell) { Group = "3-containers", Order = 6, When = WhenClause.Parse("explorerItemKubernetesRender") },
        ]);
    }
}
