using Avalonia.Headless.XUnit;
using Codalus.Projects.Protocol;
using Codalus.Shell.Views;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.Tests;

/// <summary>
/// Shared projects in the headless shell on samples/SharedProjects: the <c>.shproj</c> loads with the files of its
/// <c>.projitems</c> and says it is shared, the commands that need an output of its own (Build, Set as Startup Project,
/// NuGet, Publish, Properties…) aren't on its context menu, and a file of it belongs to the project that compiles it.
/// </summary>
public sealed class SharedProjectShellTests
{
    private static ExplorerNode? Find(ExplorerNode node, string id)
    {
        if (node.Id == id)
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (Find(child, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<ExplorerNode> All(ExplorerNode node) => node.Children.SelectMany(All).Prepend(node);

    [AvaloniaFact]
    public async Task A_shared_project_shows_its_files_and_is_not_built_on_its_own()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        var folder = f.CopySample("SharedProjects");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "SharedProjects.slnx"));
        var shared = Path.Combine(folder, "Shared", "Shared.shproj");
        var app = Path.Combine(folder, "App", "App.csproj");
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 300);
        Assert.Equal(ProjectStates.Loaded, f.Shell.Solutions.Projects[shared].State);

        // Solution Explorer: the shared project says so, with the files its .projitems lists and no Dependencies.
        var explorer = f.Shell.Explorer;
        await ShellFixture.PumpUntil(() => explorer.Root is { } root && Find(root, "p:" + shared) is { Detail: "(shared)" }, seconds: 60);
        var node = Find(explorer.Root!, "p:" + shared)!;
        Assert.False(node.IsWarning);
        var files = All(node).Where(n => n.Kind == ExplorerNodeKind.File).Select(n => n.Path).ToList();
        Assert.Contains(Path.Combine(folder, "Shared", "Greeter.cs"), files);
        Assert.Contains(Path.Combine(folder, "Shared", "Models", "Person.cs"), files);
        Assert.Contains(Path.Combine(folder, "Shared", "notes.txt"), files);
        Assert.DoesNotContain(Path.Combine(folder, "Shared", "Unlisted.cs"), files);
        Assert.DoesNotContain(All(node), n => n.Kind is ExplorerNodeKind.Dependencies or ExplorerNodeKind.Message);

        // Its context menu has none of the commands that build, restore, pack, publish or start it; the app's has them.
        string[] needOutput = ["build.buildProject", "build.rebuildProject", "build.cleanProject", "run.setStartupProject", "project.pack", "packages.manage", "project.references", "project.properties",
            "solution.restore", "solution.projectDependencies", "project.publish", "web.manageUserSecrets", "interactive.initializeWithProject", "fsi.sendReferences", "project.exportTemplate"];
        IReadOnlyList<string> Menu() => [.. f.Shell.Workbench.Menus.GetItems(SolutionExplorerView.ContextMenuLocation).Select(i => i.Command)];
        IReadOnlyList<string> AddMenu() => [.. f.Shell.Workbench.Menus.GetItems(SolutionExplorerView.AddMenuLocation).Select(i => i.Command)];
        string[] addsToAnOutput = ["project.addReference", "web.serviceReferences", "wcf.addServiceReference", "containers.addDockerSupport", "web.addScaffoldedItem"];
        explorer.Reveal("p:" + shared);
        explorer.Selected = explorer.Rows.First(r => r.Id == "p:" + shared);
        Assert.Equal(true, f.Shell.Workbench.Context.GetValue("explorerProjectShared"));
        Assert.Empty(Menu().Intersect(needOutput));
        Assert.Contains("explorer.rename", Menu());
        Assert.Empty(AddMenu().Intersect(addsToAnOutput));
        Assert.Contains("project.addNewItem", AddMenu());
        explorer.Reveal("p:" + app);
        explorer.Selected = explorer.Rows.First(r => r.Id == "p:" + app);
        Assert.Equal(false, f.Shell.Workbench.Context.GetValue("explorerProjectShared"));
        Assert.Equal(needOutput.Order(), Menu().Intersect(needOutput).Order());
        Assert.Equal(addsToAnOutput.Order(), AddMenu().Intersect(addsToAnOutput).Order());

        // Build Project on it (from the palette, or the Build menu) says why nothing is built.
        var last = f.Shell.Builds.LastBuild;
        Assert.False(await f.Shell.BuildProjectAsync(BuildTargets.Build, shared));
        Assert.Equal("Shared is a shared project: its files build with the projects that import them.", f.Shell.StatusBar.Message);
        Assert.Same(last, f.Shell.Builds.LastBuild);

        // A file of the shared project is the app's to build: Build Project with it in the editor builds the app.
        explorer.Selected = null;
        await f.Shell.OpenFileAsync(Path.Combine(folder, "Shared", "Greeter.cs"), preview: false);
        Assert.True(await f.Shell.BuildProjectAsync(BuildTargets.Build), f.Shell.Builds.Channel.GetText());
        Assert.Equal(app, f.Shell.Builds.LastBuild?.Request.Project);
        Assert.True(File.Exists(Path.Combine(folder, "App", "bin", "Debug", "net10.0", "App.dll")));

        // The solution builds, without the shared project.
        Assert.True(await f.Shell.BuildAsync(BuildTargets.Build, null), f.Shell.Builds.Channel.GetText());
    }
}
