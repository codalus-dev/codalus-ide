using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Projects.Protocol;
using Codalus.Shell.ViewModels;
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

        // So do the other commands that need an output, packages or properties of its own, which the menu bar and the
        // palette still reach with it selected: none runs on it, opens a page for it or makes it the startup project.
        explorer.Reveal("p:" + shared);
        explorer.Selected = explorer.Rows.First(r => r.Id == "p:" + shared);
        void Refused(string command)
        {
            Assert.True(f.Shell.StatusBar.Message == "Shared is a shared project: its files build with the projects that import them.", command + ": " + f.Shell.StatusBar.Message);
            f.Shell.StatusBar.ShowMessage("-", TimeSpan.FromSeconds(1));
        }

        f.Shell.StatusBar.ShowMessage("-", TimeSpan.FromSeconds(1));
        Assert.Empty(await f.Shell.PackAsync(null));
        Refused("Pack");
        Assert.Null(f.Shell.OpenPackageManager(null));
        Refused("Manage NuGet Packages");
        Assert.Null(f.Shell.OpenProjectProperties(null));
        Refused("Project Properties");
        Assert.Null(f.Shell.OpenReferenceManager(null));
        Refused("Reference Manager");
        Assert.Null(f.Shell.OpenPublish(null));
        Refused("Publish");
        Assert.Null(f.Shell.OpenServiceReferences());
        Refused("Service References");
        await f.Shell.ManageUserSecretsAsync(shared);
        Refused("Manage User Secrets");
        Assert.Null(await f.Shell.AddDockerSupportAsync(shared));
        Refused("Docker Support");
        var startup = f.Shell.Runs.StartupProject;
        f.Shell.SetStartupProject(shared);
        Refused("Set as Startup Project");
        Assert.Equal(startup, f.Shell.Runs.StartupProject);
        Assert.Null(f.Shell.OpenAddScaffoldedItem());
        Refused("Add New Scaffolded Item");
        Assert.True(explorer.AddProjectReferenceAsync().IsCompleted, "Add Project Reference offered projects to reference from the shared project.");
        Refused("Add Project Reference");
        Assert.Empty(f.Shell.Layout.Documents.OfType<ProjectPropertiesDocument>());
        Assert.Empty(f.Shell.Layout.Documents.OfType<PackageManagerDocument>());

        // Export Template doesn't offer it as a project template.
        var export = f.Shell.OpenExportTemplate()!;
        Assert.Equal([app], export.Projects.Select(p => p.Path));
        Assert.Equal(app, export.Project?.Path);
        f.Shell.Layout.CloseDocument(f.Shell.Layout.Documents.OfType<SolutionManagementDocument>().Single(d => d.ViewModel is ExportTemplateViewModel));

        // A file of the shared project is the app's to build: Build Project with it in the editor builds the app.
        explorer.Selected = null;
        await f.Shell.OpenFileAsync(Path.Combine(folder, "Shared", "Greeter.cs"), preview: false);
        Assert.True(await f.Shell.BuildProjectAsync(BuildTargets.Build), f.Shell.Builds.Channel.GetText());
        Assert.Equal(app, f.Shell.Builds.LastBuild?.Request.Project);
        Assert.True(File.Exists(Path.Combine(folder, "App", "bin", "Debug", "net10.0", "App.dll")));

        // The solution builds, without the shared project.
        Assert.True(await f.Shell.BuildAsync(BuildTargets.Build, null), f.Shell.Builds.Channel.GetText());
    }

    [AvaloniaFact]
    public async Task A_dotnet_new_template_on_a_shared_project_no_project_imports_says_why_in_full()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        // The size of a 1600 x 1000 screen at a scale of 2, where QA saw the error squeeze the templates out of the page.
        f.Window.Width = 800;
        f.Window.Height = 500;
        var folder = f.CopySample("SharedProjects");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        var app = Path.Combine(folder, "App", "App.csproj");
        File.WriteAllText(app, File.ReadAllText(app).Replace("""  <Import Project="..\Shared\Shared.projitems" Label="Shared" />""", string.Empty, StringComparison.Ordinal));
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "SharedProjects.slnx"));
        var shared = Path.Combine(folder, "Shared", "Shared.shproj");
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 300);

        // dotnet new has no project to run for: Add New Item says so, and what to do, in words that fit the page.
        var add = f.Shell.OpenAddNewItem(shared)!;
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<AddNewItemView>().Any());
        await ShellFixture.PumpUntil(() => !add.IsLoading && add.Templates.Any(t => t.Template.ShortName == "editorconfig"), seconds: 90);
        add.Selected = add.Templates.First(t => t.Template.ShortName == "editorconfig");
        Assert.Null(await add.AddAsync());
        Assert.StartsWith("No project imports Shared.shproj yet", add.Error, StringComparison.Ordinal);
        Assert.Contains("Label=\"Shared\"", add.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder, "Shared", ".editorconfig")));

        var view = f.Window.GetVisualDescendants().OfType<AddNewItemView>().Single();
        // The error's scroller lays its text out once it shows.
        TextBlock? found = null;
        await ShellFixture.PumpUntil(() => (found = view.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "ErrorText")) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
        var error = found!;
        var right = error.TranslatePoint(new Point(error.Bounds.Width, 0), view)!.Value.X;
        Assert.True(right <= view.Bounds.Width, $"The error runs to {right} px, past the page's {view.Bounds.Width} px.");
        Assert.True(error.Bounds.Height > error.FontSize * 2, $"The error isn't wrapped ({error.Bounds.Height} px high).");

        // It scrolls past a few lines rather than pushing the templates out of the page or running off its bottom.
        var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "ErrorScroller");
        var bottom = scroller.TranslatePoint(new Point(0, scroller.Bounds.Height), view)!.Value.Y;
        Assert.True(bottom <= view.Bounds.Height, $"The error runs to {bottom} px, past the page's {view.Bounds.Height} px.");
        var list = view.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "TemplateList");
        // A whole row of templates still shows (the error took the list's last pixel when it sat beside the checkbox);
        // how many lines the error takes depends on the machine's fonts, so the row, not a size, is the measure.
        var rowHeight = list.GetRealizedContainers().FirstOrDefault()?.Bounds.Height ?? 0;
        Assert.True(rowHeight > 0 && list.Bounds.Height >= rowHeight,
            $"Not a row of templates is left: {list.Bounds.Height} px for a {rowHeight} px row (page {view.Bounds.Height}, error {scroller.Bounds.Height}, text {error.Bounds.Height}, font {error.FontSize}).");
    }
}
