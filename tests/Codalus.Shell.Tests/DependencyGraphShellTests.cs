using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Workbench.CodeMaps;

namespace Codalus.Shell.Tests;

/// <summary>View Dependency Graph (M87) on a solution restored from a mock feed, through the real build host.</summary>
public sealed class DependencyGraphShellTests
{
    /// <summary>App (Contoso.Web, which brings in Contoso.Json 1.0.0, and Contoso.Old), Lib (Contoso.Json 2.0.0 and Contoso.Plain) and Tool, which references Lib.</summary>
    private static async Task<(CodeMapDocument Graph, string Root)> OpenAsync(ShellFixture f, MockAuditFeed feed, string? project = null)
    {
        f.Window.Width = 1400;
        f.Window.Height = 900;
        var root = Path.Combine(f.UserData, "graph");
        var solution = feed.WriteSolution(root);
        Directory.CreateDirectory(Path.Combine(root, "Tool"));
        File.WriteAllText(Path.Combine(root, "Tool", "Tool.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(solution, """<Solution><Project Path="App/App.csproj" /><Project Path="Lib/Lib.csproj" /><Project Path="Tool/Tool.csproj" /></Solution>""");
        FixtureSdk.Pin(root);
        f.Shell.Trust.Trust(root);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions is { RestoreState: "succeeded", Progress.Completed: true } && f.Shell.Solutions.Projects.Values.Count(p => p.Restored) == 3, seconds: 180);
        await f.Shell.ViewDependencyGraphAsync(project is null ? null : Path.Combine(root, project, project + ".csproj"));
        var graph = Assert.IsType<CodeMapDocument>(f.Shell.Layout.ActiveDocument);
        await ShellFixture.PumpUntil(() => graph is { IsBusy: false, NodeVisuals.Count: > 0 }, seconds: 60, () => $"error '{graph.Error}'");
        return (graph, root);
    }

    private static string[] Labels(CodeMapDocument graph) => [.. graph.NodeVisuals.Select(n => n.Label)];

    private static void Answer(ShellFixture f, string button) => f.Shell.Dialogs.Buttons.Single(b => b.Label == button).Command.Execute(null);

    [AvaloniaFact]
    public async Task Projects_and_packages_show_transitive_ones_on_request_and_why_one_is_here()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (graph, _) = await OpenAsync(f, feed, "Lib");

        // The projects and what they reference; the project whose menu it came from is selected. Looking isn't a change to save.
        Assert.Equal(["App", "Lib", "Tool", "Contoso.Json 2.0.0", "Contoso.Old 1.0.0", "Contoso.Plain 1.0.0", "Contoso.Web 1.0.0"], Labels(graph));
        Assert.Equal("project:Lib/Lib.csproj", graph.SelectedId);
        Assert.False(graph.IsModified);
        Assert.Null(graph.Note);
        Assert.Contains(graph.LinkVisuals, l => l is { Source: "project:Tool/Tool.csproj", Target: "project:Lib/Lib.csproj", Category: DependencyGraph.ProjectReference });
        Assert.Contains(graph.LinkVisuals, l => l is { Source: "project:App/App.csproj", Target: "package:contoso.web/1.0.0", Category: DependencyGraph.PackageReference });

        // The menu is a dependency graph's, not a code map's.
        Assert.True(graph.OpenProjectFileCommand.CanExecute(null));
        Assert.False(graph.ShowPackageCommand.CanExecute(null));
        Assert.False(graph.RelatedCommand.CanExecute("calls"));
        Assert.Equal(["Tool"], graph.RemovableReferences.Select(r => r.Label));

        graph.ShowTransitive = true;
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.Count == 8);
        var json = graph.NodeVisuals.Single(n => n.Label == "Contoso.Json 1.0.0");
        Assert.True(json is { External: true, Warning: true }, "the transitive package is drawn dashed, and as one with another version");
        Assert.Contains("Other versions in the solution: 2.0.0", json.Tip, StringComparison.Ordinal);

        // Why Is This Here, from the whole graph; no project references it, so there's nothing to remove.
        graph.SelectNode(json.Id);
        Assert.False(graph.CanRemoveReference);
        graph.WhyCommand.Execute(null);
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.Count == 3);
        Assert.Equal(["App", "Contoso.Json 1.0.0", "Contoso.Web 1.0.0"], Labels(graph));
        Assert.Equal("Every path to Contoso.Json 1.0.0", graph.PathsText);
        Assert.Equal(json.Id, graph.SelectedId);

        // QA: the menu opened by the keyboard is under its node, not the canvas; a tooltip went on showing after the graph changed.
        var view = f.Window.GetVisualDescendants().OfType<CodeMapView>().Single(v => ReferenceEquals(v.DataContext, graph));
        var canvas = view.GetVisualDescendants().OfType<GraphCanvas>().Single();
        canvas.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
        Assert.Equal(canvas.ToScreen(canvas.SelectedNode!.Box), canvas.ContextMenu!.PlacementRect);
        canvas.ContextMenu.Close();
        ToolTip.SetTip(canvas, "of a node that goes");
        graph.ShowAllCommand.Execute(null);
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.Count == 8);
        Assert.False(graph.HasPaths);
        ShellFixture.Pump();
        Assert.Null(ToolTip.GetTip(canvas));

        // A filter takes the place of the paths, and the paths of a filter (QA: it did nothing while they showed).
        graph.ShowPathsTo(json.Id);
        await ShellFixture.PumpUntil(() => graph.HasPaths);
        graph.Filter = "plain";
        await ShellFixture.PumpUntil(() => !graph.HasPaths && graph.NodeVisuals.Any(n => n.Label == "Contoso.Plain 1.0.0") && graph.NodeVisuals.Count == 3);
        Assert.Equal(["Lib", "Tool", "Contoso.Plain 1.0.0"], Labels(graph));
        graph.ShowPathsTo(json.Id);
        await ShellFixture.PumpUntil(() => graph.HasPaths);
        Assert.Empty(graph.Filter);
        graph.ShowAllCommand.Execute(null);
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.Count == 8);
        graph.Filter = "nothing has this";
        await ShellFixture.PumpUntil(() => graph.IsMapEmpty);
        Assert.StartsWith("No project or package here has that in its name.", graph.EmptyText, StringComparison.Ordinal);

        // The same graph comes back, not a second one.
        await f.RunAsync("packages.viewDependencyGraph");
        Assert.Same(graph, f.Shell.Layout.ActiveDocument);
    }

    [AvaloniaFact]
    public async Task A_reference_is_removed_after_asking_and_the_graph_follows_the_projects()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (graph, root) = await OpenAsync(f, feed);
        var app = Path.Combine(root, "App", "App.csproj");
        var tool = Path.Combine(root, "Tool", "Tool.csproj");

        graph.SelectNode("package:contoso.old/1.0.0");
        var remove = Assert.Single(graph.RemovableReferences);
        remove.Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.Request is not null);
        Assert.Equal("Remove the reference to Contoso.Old from App?", f.Shell.Dialogs.Request!.Message);
        Answer(f, "Cancel");
        ShellFixture.Pump();
        Assert.Contains("Contoso.Old", File.ReadAllText(app), StringComparison.Ordinal);

        remove.Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.Request is not null);
        Answer(f, "Remove");
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.All(n => n.Label != "Contoso.Old 1.0.0"), seconds: 120, () => $"error '{graph.Error}'");
        Assert.DoesNotContain("Contoso.Old", File.ReadAllText(app), StringComparison.Ordinal);

        graph.SelectNode("project:Lib/Lib.csproj");
        Assert.Single(graph.RemovableReferences).Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.Request is not null);
        Answer(f, "Remove");
        await ShellFixture.PumpUntil(() => graph.LinkVisuals.All(l => l.Category != DependencyGraph.ProjectReference), seconds: 120, () => $"error '{graph.Error}'");
        Assert.DoesNotContain("ProjectReference", File.ReadAllText(tool), StringComparison.Ordinal);

        // QA: the legend went on naming a kind of link that was gone (a cycle, once broken).
        Assert.DoesNotContain(graph.Legend, l => l.Category == DependencyGraph.ProjectReference);
        Assert.Contains(graph.Legend, l => l.Category == DependencyGraph.PackageReference);
    }

    [AvaloniaFact]
    public void Zoom_to_fit_shows_all_of_a_graph_as_wide_as_a_large_solutions()
    {
        // QA: with transitive packages, a 92-project solution is a strip some 17,000 wide, and fitting it stopped at 10 %.
        var canvas = new GraphCanvas { Width = 800, Height = 400 };
        var window = new Window { Content = canvas, Width = 800, Height = 400 };
        window.Show();
        GraphNodeVisual[] nodes = [.. Enumerable.Range(0, 200).Select(i => new GraphNodeVisual($"n{i}", $"n{i}", "package", "Package") { Box = new Avalonia.Rect(i * 100, 0, 90, 28) })];
        canvas.SetGraph(nodes, [], fit: true);
        canvas.ZoomToFit();
        Assert.True(canvas.ToScreen(nodes[0].Box).Left >= 0);
        Assert.True(canvas.ToScreen(nodes[^1].Box).Right <= canvas.Bounds.Width, $"the last node ends at {canvas.ToScreen(nodes[^1].Box).Right}");
        var fitted = canvas.Zoom;
        canvas.ZoomBy(1.25);
        Assert.True(canvas.Zoom > fitted);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_saved_graph_opens_as_it_was_and_reads_the_solution_when_asked_for_more()
    {
        await using var feed = MockAuditFeed.Sample();
        await using var f = ShellFixture.Create();
        var (graph, root) = await OpenAsync(f, feed);
        graph.ShowTransitive = true;
        await ShellFixture.PumpUntil(() => graph.NodeVisuals.Count == 8);
        var path = Path.Combine(root, "Dependencies.dgml");
        await File.WriteAllTextAsync(path, graph.Map.ToDgml(graph.Direction).Save(), TestContext.Current.CancellationToken);

        var saved = f.Shell.OpenCodeMap(path);
        await ShellFixture.PumpUntil(() => saved is { IsBusy: false, NodeVisuals.Count: 8 }, seconds: 30, () => $"error '{saved.Error}'");
        Assert.True(saved is { IsDependencyGraph: true, ShowTransitive: true, IsModified: false });
        Assert.Contains(saved.NodeVisuals, n => n is { Label: "Contoso.Json 1.0.0", Warning: true, Icon: "package" });
        Assert.Contains("Label=\"Project Reference\"", File.ReadAllText(path), StringComparison.Ordinal);

        saved.ShowTransitive = false;
        await ShellFixture.PumpUntil(() => saved.NodeVisuals.Count == 7);
        Assert.True(saved.IsModified);

        // Enter on a package opens it in the package manager; the view shows the graph's own toolbar.
        Assert.Contains(f.Window.GetVisualDescendants().OfType<CodeMapView>(), v => ReferenceEquals(v.DataContext, saved));
        saved.Activate("package:contoso.plain/1.0.0");
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is PackageManagerDocument);
        Assert.Equal("Contoso.Plain", ((PackageManagerDocument)f.Shell.Layout.ActiveDocument!).ViewModel.Search);
    }
}
