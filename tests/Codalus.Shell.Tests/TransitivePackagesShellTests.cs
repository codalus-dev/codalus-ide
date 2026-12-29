using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.Tests;

/// <summary>
/// Where a project's packages come from, through the real build host: Transitive Packages in Solution Explorer, "from …",
/// the grouping and "Why is this package here?" in the NuGet Package Manager, and the ways between them and the graph.
/// Contoso.Web references Contoso.Services and a package; Services references Contoso.Data, whose package needs another.
/// </summary>
public sealed class TransitivePackagesShellTests
{
    private const string Greeting = "Codalus.Sample.Greeting";
    private const string Text = "Codalus.Sample.Text";
    private const string Licensed = "Codalus.Sample.Licensed";
    private static readonly string[] s_projects = ["Data", "Services", "Web"];

    private static async Task<string> OpenAsync(ShellFixture f)
    {
        f.Window.Width = 1600;
        f.Window.Height = 1000;
        var folder = f.CopySample("Packages");
        Write("Contoso.Data", $"""<PackageReference Include="{Greeting}" Version="1.1.0" />""");
        Write("Contoso.Services", """<ProjectReference Include="..\Contoso.Data\Contoso.Data.csproj" />""");
        Write("Contoso.Web", $"""<PackageReference Include="{Licensed}" Version="1.0.0" /><ProjectReference Include="..\Contoso.Services\Contoso.Services.csproj" />""");
        var solution = Path.Combine(folder, "Contoso.slnx");
        File.WriteAllText(solution, $"<Solution>{string.Concat(s_projects.Select(n => $"""<Project Path="src/Contoso.{n}/Contoso.{n}.csproj" />"""))}</Solution>");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(
            () => f.Shell.Solutions is { RestoreState: "succeeded", Progress.Completed: true } && f.Shell.Solutions.Projects.Values.Count(p => p.Restored) == 3,
            seconds: 180, () => $"restore {f.Shell.Solutions.RestoreState}, {f.Shell.Solutions.Projects.Values.Count(p => p.Restored)} restored");
        return Path.Combine(folder, "src", "Contoso.Web", "Contoso.Web.csproj");

        void Write(string name, string references)
        {
            var directory = Directory.CreateDirectory(Path.Combine(folder, "src", name)).FullName;
            File.WriteAllText(Path.Combine(directory, name + ".csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>{references}</ItemGroup>
                </Project>
                """);
        }
    }

    private static string Describe(SolutionExplorerViewModel explorer) => string.Join("\n", explorer.Rows.Select(r => $"{new string(' ', r.Depth)}{r.Name} {r.Detail} {r.Source}"));

    private static ExplorerRowViewModel[] Below(SolutionExplorerViewModel explorer, ExplorerRowViewModel row) =>
        [.. explorer.Rows.Skip(explorer.Rows.IndexOf(row) + 1).TakeWhile(r => r.Depth > row.Depth)];

    private static async Task<PackageManagerViewModel> ManagerAsync(ShellFixture f)
    {
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is PackageManagerDocument);
        var vm = ((PackageManagerDocument)f.Shell.Layout.ActiveDocument!).ViewModel;
        await ShellFixture.PumpUntil(() => vm.Rows.Any(r => r.Id == Text) && !vm.IsLoading, seconds: 60, () => $"tab {vm.Tab}, rows [{string.Join(", ", vm.Rows.Select(r => r.Id))}], error '{vm.Error}'");
        return vm;
    }

    [AvaloniaFact]
    public async Task Solution_Explorer_lists_finds_and_reveals_them_with_what_brings_them_in()
    {
        await using var f = ShellFixture.Create();
        var web = await OpenAsync(f);
        var explorer = f.Shell.Explorer;

        // Selected from somewhere else: the project, Dependencies and Transitive Packages open down to it.
        Assert.True(explorer.RevealTransitivePackage(web, Text));
        ShellFixture.Pump();
        var text = explorer.Selected!;
        Assert.Equal((Text, "(1.0.0)", "Contoso.Services", ExplorerNodeKind.TransitivePackage), (text.Name, text.Detail, text.Source, text.Node.Kind));
        Assert.Equal($"{Text} 1.0.0\nfrom Contoso.Services", text.ToolTip);
        Assert.Contains("from Contoso.Services", text.AccessibleName, StringComparison.Ordinal);
        var group = explorer.Rows[explorer.Rows.IndexOf(text) - 2];
        Assert.Equal(("Transitive Packages", "(2)"), (group.Name, group.Detail));
        Assert.False(explorer.RevealTransitivePackage(web, Licensed)); // its own

        // The package's own row is open or closed by the user alone; opened, the whole way to it shows.
        Assert.False(text.IsExpanded);
        explorer.Toggle(text);
        ShellFixture.Pump();
        text = explorer.Rows.Single(r => r.Id == text.Id);
        Assert.Equal(["Contoso.Services", "Contoso.Data", Greeting, Text], Below(explorer, text).Select(r => r.Name));

        // Its commands are in the menu, and Properties say what it comes from.
        Assert.Equal(true, f.Shell.Workbench.Context.GetValue("explorerItemIsPackage"));

        // QA: from the keyboard, the menu opened where the pointer last was instead of under the row.
        var list = f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().Single().FindControl<ListBox>("List")!;
        await ShellFixture.PumpUntil(() => list.ContainerFromItem(text) is not null);
        var request = new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent };
        ContextMenu? menu = null;
        using (MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => menu = m))
        {
            list.ContainerFromItem(text)!.RaiseEvent(request);
            await ShellFixture.PumpUntil(() => menu is not null);
        }

        Assert.True(request.Handled);
        Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu!.Placement);
        menu.Close();
        await f.Shell.PropertiesWindow.RefreshAsync();
        var rows = f.Shell.PropertiesWindow.Categories.SelectMany(c => c.Rows).ToList();
        Assert.Equal("Contoso.Services", rows.Single(r => r.Name == "Comes From").Value);

        // The search finds it under every project that gets it, and not each step of the ways to it.
        explorer.Filter = Text;
        await ShellFixture.PumpUntil(() => !explorer.IsFiltering && explorer.Rows.Any(r => r.Name == Text), describe: () => Describe(explorer));
        Assert.Equal(["Contoso.Data", "Contoso.Services", "Contoso.Web"], explorer.Rows.Where(r => r.Node.Kind == ExplorerNodeKind.TransitivePackage).Select(r => Path.GetFileNameWithoutExtension(r.Node.ProjectPath!)));
        Assert.DoesNotContain(explorer.Rows, r => r.Node.Kind == ExplorerNodeKind.PackagePathStep);

        // QA: a found package can still be opened while the search shows, to see the way to it.
        var found = explorer.Rows.Single(r => r.Node.Kind == ExplorerNodeKind.TransitivePackage && r.Node.ProjectPath == web);
        explorer.Toggle(found);
        ShellFixture.Pump();
        Assert.Equal(["Contoso.Services", "Contoso.Data", Greeting, Text], Below(explorer, explorer.Rows.Single(r => r.Id == found.Id)).Select(r => r.Name));
    }

    [AvaloniaFact]
    public async Task The_package_manager_says_what_each_comes_from_groups_by_it_and_shows_the_way()
    {
        await using var f = ShellFixture.Create();
        var web = await OpenAsync(f);

        // Show in NuGet Package Manager, from Solution Explorer.
        Assert.True(f.Shell.Explorer.RevealTransitivePackage(web, Text));
        await f.RunAsync("packages.showInManager");
        var vm = await ManagerAsync(f);
        Assert.Equal("NuGet: Contoso.Web", vm.Title);
        await ShellFixture.PumpUntil(() => vm is { Tab: PackageTab.Installed, Selected.Id: Text, Details.Why: not null });
        Assert.Equal(["Top-level packages", Licensed, "Transitive packages (2)", Greeting, Text], vm.Rows.Select(r => r.Id));
        Assert.All(vm.Rows.Where(r => r.IsTransitive), r => Assert.Equal("from Contoso.Services", r.From));

        // Why: from the project's own reference down; it used to start at Contoso.Data too, which Contoso.Web doesn't reference.
        Assert.Equal(["Contoso.Services", "Contoso.Data", Greeting, Text], vm.Details!.Why!.Rows.Select(r => r.Name));
        Assert.Equal([0, 1, 2, 3], vm.Details.Why.Rows.Select(r => r.Depth));
        Assert.True(vm.Details.Why.Rows[^1] is { IsTarget: true, Detail: "(1.0.0)", HasChildren: false });
        var tree = f.Window.GetVisualDescendants().OfType<PackageManagerView>().Single().GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "WhyTree");
        await ShellFixture.PumpUntil(() => tree.IsEffectivelyVisible && tree.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Inlines?.Text?.StartsWith("Contoso.Data", StringComparison.Ordinal) == true));

        // The search looks at what they come from too.
        vm.Search = "contoso.serv";
        await ShellFixture.PumpUntil(() => vm.Rows.Count == 3);
        Assert.Equal(["Transitive packages (2)", Greeting, Text], vm.Rows.Select(r => r.Id));

        // QA: with nothing found, it said that no packages are installed.
        vm.Search = "nothing has this";
        await ShellFixture.PumpUntil(() => vm.IsEmpty);
        Assert.Equal("No packages match your search.", vm.EmptyText);
        vm.Search = string.Empty;
        await ShellFixture.PumpUntil(() => vm.Rows.Count == 5);

        // Grouped by source: the group says where its packages come from, so its rows don't. What was selected stays so.
        vm.Selected = vm.Rows.Single(r => r.Id == Text);
        vm.GroupIndex = 1;
        Assert.Equal(["Top-level packages", Licensed, "Transitive, from Contoso.Services (2)", Greeting, Text], vm.Rows.Select(r => r.Id));
        Assert.All(vm.Rows, r => Assert.Null(r.From));
        Assert.Equal(Text, vm.Selected?.Id);
        vm.Tab = PackageTab.Updates;
        Assert.False(vm.CanGroupBySource);
        vm.Tab = PackageTab.Installed;
        await ShellFixture.PumpUntil(() => vm.Rows.Any(r => r.Id == Text));

        // Its buttons: Solution Explorer, and the dependency graph.
        vm.Selected = vm.Rows.Single(r => r.Id == Greeting);
        await ShellFixture.PumpUntil(() => vm.Details is { Id: Greeting, Why: not null });
        vm.Details!.ShowInSolutionExplorerCommand.Execute(null);
        ShellFixture.Pump();
        Assert.True(f.Shell.Explorer.Selected is { Name: Greeting, Node.Kind: ExplorerNodeKind.TransitivePackage });
        vm.Details.ShowInDependencyGraphCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is CodeMapDocument { IsBusy: false, HasPaths: true }, seconds: 60);
        var graph = (CodeMapDocument)f.Shell.Layout.ActiveDocument!;
        Assert.Equal($"Every path to {Greeting} 1.1.0", graph.PathsText);

        // A package the project references itself has no "Why".
        f.Shell.OpenPackageManager(web);
        vm = await ManagerAsync(f);
        vm.Selected = vm.Rows.Single(r => r.Id == Licensed);
        await ShellFixture.PumpUntil(() => vm.Details is { Id: Licensed, IsLoading: false });
        Assert.Null(vm.Details!.Why);
    }
}
