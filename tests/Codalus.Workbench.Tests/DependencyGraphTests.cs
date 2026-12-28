using Codalus.Projects.Protocol;
using Codalus.Workbench.CodeMaps;
using Xunit;

namespace Codalus.Workbench.Tests;

/// <summary>The projects and packages of a solution as a graph (M87).</summary>
public sealed class DependencyGraphTests
{
    private const string Framework = "net10.0";

    private static readonly string s_root = Path.Combine(Path.GetTempPath(), "Contoso");

    private static string PathOf(string name) => Path.Combine(s_root, "src", name, name + ".csproj");

    private static ProjectInfo Project(string name, string[] projects, (string Id, string Version)[] packages, params (string Id, string Version, string[] Needs)[] restored) =>
        new(PathOf(name), name, ProjectStates.Loaded, null, [Framework], "Library", [],
            [
                .. projects.Select(p => new ReferenceInfo(ReferenceKinds.Project, p, null, PathOf(p), Framework, true)),
                .. packages.Select(p => new ReferenceInfo(ReferenceKinds.Package, p.Id, p.Version, null, Framework, restored.Any(r => r.Id == p.Id))),
            ],
            [], restored.Length > 0)
        {
            Packages = [.. restored.Select(r => new PackageDependencyInfo(Framework, r.Id, r.Version, r.Needs))],
        };

    /// <summary>Web references Core and Contoso.Http, which brings in Contoso.Json 2.0; Core asks for Contoso.Json 1.0.</summary>
    private static DependencyGraph Sample() => DependencyGraph.Build(
        [
            Project("Web", ["Core"], [("Contoso.Http", "3.0.0")],
                ("Contoso.Http", "3.0.0", ["Contoso.Json"]), ("Contoso.Json", "2.0.0", ["Contoso.Text"]), ("Contoso.Text", "1.0.0", [])),
            Project("Core", [], [("Contoso.Json", "1.0.0")], ("Contoso.Json", "1.0.0", [])),
        ],
        s_root);

    private static string[] Names(IEnumerable<DependencyNode> nodes) => [.. nodes.Select(n => n.Version is null ? n.Name : $"{n.Name} {n.Version}")];

    private static string[] Lines(IEnumerable<DependencyEdge> edges) => [.. edges.Select(e => $"{e.Source} -> {e.Target} {e.Category}").Order(StringComparer.Ordinal)];

    [Fact]
    public void Projects_and_the_packages_they_ask_for_show_and_transitive_ones_on_request()
    {
        var graph = Sample();

        var (nodes, edges) = graph.Select(new DependencyGraphOptions());
        Assert.Equal(["Core", "Web", "Contoso.Http 3.0.0", "Contoso.Json 1.0.0"], Names(nodes));
        Assert.Equal(
            [
                "project:src/Core/Core.csproj -> package:contoso.json/1.0.0 PackageReference",
                "project:src/Web/Web.csproj -> package:contoso.http/3.0.0 PackageReference",
                "project:src/Web/Web.csproj -> project:src/Core/Core.csproj ProjectReference",
            ],
            Lines(edges));

        (nodes, edges) = graph.Select(new DependencyGraphOptions(Transitive: true));
        Assert.Equal(["Core", "Web", "Contoso.Http 3.0.0", "Contoso.Json 1.0.0", "Contoso.Json 2.0.0", "Contoso.Text 1.0.0"], Names(nodes));
        Assert.Contains("package:contoso.http/3.0.0 -> package:contoso.json/2.0.0 PackageDependency", Lines(edges));
        Assert.False(graph.Find("package:contoso.json/2.0.0")!.Direct);
        Assert.Empty(graph.NotRestored);
    }

    [Fact]
    public void A_package_in_two_versions_says_so_on_both()
    {
        var graph = Sample();

        Assert.Equal(["2.0.0"], graph.Find("package:contoso.json/1.0.0")!.OtherVersions);
        Assert.Equal(["1.0.0"], graph.Find("package:contoso.json/2.0.0")!.OtherVersions);
        Assert.Empty(graph.Find("package:contoso.http/3.0.0")!.OtherVersions);
    }

    [Fact]
    public void Why_shows_every_path_to_a_package_through_transitive_ones_too()
    {
        var (nodes, edges) = Sample().Select(new DependencyGraphOptions(PathsTo: "package:contoso.text/1.0.0"));

        Assert.Equal(["Web", "Contoso.Http 3.0.0", "Contoso.Json 2.0.0", "Contoso.Text 1.0.0"], Names(nodes));
        Assert.Equal(3, edges.Count);
    }

    [Fact]
    public void Why_leaves_out_a_project_where_the_same_package_brings_in_another_version()
    {
        // Both use Contoso.Http 3.0.0, but Web gets Contoso.Json 2.0.0 with it and Worker 1.0.0.
        var graph = DependencyGraph.Build(
            [
                Project("Web", [], [("Contoso.Http", "3.0.0"), ("Contoso.Json", "2.0.0")], ("Contoso.Http", "3.0.0", ["Contoso.Json"]), ("Contoso.Json", "2.0.0", [])),
                Project("Worker", [], [("Contoso.Http", "3.0.0")], ("Contoso.Http", "3.0.0", ["Contoso.Json"]), ("Contoso.Json", "1.0.0", [])),
            ],
            s_root);

        var (nodes, edges) = graph.Select(new DependencyGraphOptions(PathsTo: "package:contoso.json/2.0.0"));
        Assert.Equal(["Web", "Contoso.Http 3.0.0", "Contoso.Json 2.0.0"], Names(nodes));
        Assert.Equal(3, edges.Count);
        Assert.Equal(["Worker", "Contoso.Http 3.0.0", "Contoso.Json 1.0.0"], Names(graph.Select(new DependencyGraphOptions(PathsTo: "package:contoso.json/1.0.0")).Nodes));
    }

    [Fact]
    public void A_filter_shows_the_matches_and_what_leads_to_them()
    {
        var graph = Sample();

        Assert.Equal(["Core", "Web", "Contoso.Json 1.0.0"], Names(graph.Select(new DependencyGraphOptions(Filter: "json")).Nodes));
        Assert.Equal(["Core", "Web", "Contoso.Http 3.0.0", "Contoso.Json 1.0.0", "Contoso.Json 2.0.0"], Names(graph.Select(new DependencyGraphOptions(Transitive: true, Filter: " JSON ")).Nodes));
        Assert.Empty(graph.Select(new DependencyGraphOptions(Filter: "nothing")).Nodes);
    }

    [Fact]
    public void Project_references_in_a_cycle_are_marked_and_those_into_it_are_not()
    {
        var graph = DependencyGraph.Build([Project("A", ["B"], []), Project("B", ["C"], []), Project("C", ["B"], []), Project("D", ["D"], [])], s_root);

        Assert.Equal(["B", "C", "D"], graph.Nodes.Where(n => n.InCycle).Select(n => n.Name));
        Assert.Equal(
            [
                "project:src/A/A.csproj -> project:src/B/B.csproj ProjectReference",
                "project:src/B/B.csproj -> project:src/C/C.csproj CyclicReference",
                "project:src/C/C.csproj -> project:src/B/B.csproj CyclicReference",
                "project:src/D/D.csproj -> project:src/D/D.csproj CyclicReference",
            ],
            Lines(graph.Edges));
    }

    [Fact]
    public void Before_a_restore_the_versions_asked_for_show_and_a_project_outside_the_solution_too()
    {
        var graph = DependencyGraph.Build([Project("Web", ["Elsewhere"], [("Contoso.Http", "3.*")])], s_root);

        Assert.Equal(["Web", "Elsewhere", "Contoso.Http 3.*"], Names(graph.Nodes));
        Assert.Equal(["Web"], graph.NotRestored);
        Assert.Equal(PathOf("Elsewhere"), graph.Find("project:src/Elsewhere/Elsewhere.csproj")!.Path);
    }

    [Fact]
    public void A_deep_chain_of_projects_is_read_without_recursion()
    {
        var graph = DependencyGraph.Build(Enumerable.Range(0, 20_000).Select(i => Project($"P{i}", i < 19_999 ? [$"P{i + 1}"] : [], [])), s_root);

        Assert.DoesNotContain(graph.Nodes, n => n.InCycle);
        Assert.Equal(20_000, graph.Select(new DependencyGraphOptions(PathsTo: "project:src/P19999/P19999.csproj")).Nodes.Count);
    }
}
