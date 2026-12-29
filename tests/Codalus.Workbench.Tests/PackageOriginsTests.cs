using Codalus.Projects.Protocol;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.Tests;

/// <summary>Where a project's transitive packages come from, and the Transitive Packages of Solution Explorer.</summary>
public sealed class PackageOriginsTests
{
    private const string Net = "net10.0";

    private static string Csproj(string name) => Path.Combine(Path.GetTempPath(), "Contoso", name, name + ".csproj");

    private static ReferenceInfo Package(string id, string framework = Net) => new(ReferenceKinds.Package, id, "1.0.0", null, framework, true);

    private static ReferenceInfo Project(string name) => new(ReferenceKinds.Project, name, null, Csproj(name), Net, true);

    private static PackageDependencyInfo Needs(string id, params string[] dependencies) => new(Net, id, "1.0.0", dependencies);

    private static ProjectInfo Restored(ReferenceInfo[] references, PackageDependencyInfo[] packages, params (string Name, string[] Needs)[] projects) =>
        new(Csproj("Contoso.Web"), "Contoso.Web", ProjectStates.Loaded, null, [Net], "Exe", [], references, [], Restored: true)
        {
            Packages = packages,
            ReferencedProjects = [.. projects.Select(p => new ProjectDependencyInfo(Net, p.Name, Csproj(p.Name), p.Needs))],
        };

    /// <summary>
    /// Contoso.Web references Logging and Contoso.Services; Services needs Mail and Contoso.Data, which needs Database and
    /// Shared.Text; Logging needs Shared.Text too.
    /// </summary>
    private static ProjectInfo Web() => Restored(
        [Project("Contoso.Services"), Package("Logging")],
        [Needs("Shared.Text"), Needs("Logging", "Shared.Text"), Needs("Mail"), Needs("Database", "Native"), Needs("Native")],
        ("Contoso.Services", ["Contoso.Data", "Mail"]),
        ("Contoso.Data", ["Shared.Text", "Database"]));

    private static string[] Paths(IEnumerable<PackagePathStep> steps) =>
        [.. steps.SelectMany(s => s.IsTarget ? [s.Name] : Paths(s.Next).Select(p => $"{s.Name} > {p}"))];

    private static ExplorerNode Dependencies(ProjectInfo info) =>
        SolutionTree.Project(new SolutionProjectInfo(info.Path, info.Name, null, null), info, trusted: true).Children.Single(n => n.Kind == ExplorerNodeKind.Dependencies);

    [Fact]
    public void Every_package_the_project_does_not_reference_has_what_brings_it_in()
    {
        var origins = PackageOrigins.Of(Web(), Net);

        Assert.Equal(4, origins.Count);
        Assert.Equal(["Database", "Mail", "Native", "Shared.Text"], origins.Packages.Select(p => p.Name));
        Assert.Equal(new PackageOrigin("Contoso.Services", Csproj("Contoso.Services")), Assert.Single(origins.Find("native")!.Origins));
        Assert.Equal(["Logging", "Contoso.Services"], origins.Find("Shared.Text")!.Origins.Select(o => o.Name)); // packages first
        Assert.Null(origins.Find("Logging")); // its own
        Assert.Null(origins.Find("Contoso.Data"));
    }

    [Fact]
    public void Paths_start_at_the_projects_own_references_and_go_down_to_the_package()
    {
        var origins = PackageOrigins.Of(Web(), Net);

        // Not at Contoso.Data, which only Contoso.Services references: the paths used to start there too.
        Assert.Equal(["Logging > Shared.Text", "Contoso.Services > Contoso.Data > Shared.Text"], Paths(origins.PathsTo("shared.text")));
        Assert.Equal(["Contoso.Services > Contoso.Data > Database > Native"], Paths(origins.PathsTo("Native")));
        Assert.Empty(origins.PathsTo("Nothing"));

        var services = origins.PathsTo("Mail").Single();
        Assert.Equal((Csproj("Contoso.Services"), null, false), (services.ProjectPath, services.Version, services.IsTarget));
        Assert.Equal((null, "1.0.0", true), (services.Next[0].ProjectPath, services.Next[0].Version, services.Next[0].IsTarget));
    }

    [Fact]
    public void Cycles_and_many_paths_end()
    {
        var cycle = PackageOrigins.Of(Restored([Package("A")], [Needs("A", "B"), Needs("B", "A", "C"), Needs("C", "B")]), Net);
        Assert.Equal(["A > B > C"], Paths(cycle.PathsTo("C")));
        Assert.Equal(["A"], cycle.Find("B")!.Origins.Select(o => o.Name));

        // Every package needs every later one: more than a billion paths, of which only the asked ones are made.
        var names = Enumerable.Range(0, 32).Select(i => $"Pkg{i:00}").ToArray();
        var dense = PackageOrigins.Of(Restored([Package(names[0])], [.. names.Select((n, i) => Needs(n, names[(i + 1)..]))]), Net);
        Assert.Equal(31, dense.Packages.Count);
        Assert.Equal(names[1..], dense.PathsTo("Pkg31").Single().Next.Select(s => s.Name));
    }

    [Fact]
    public void A_framework_that_is_a_package_brings_packages_in_and_each_framework_has_its_own()
    {
        const string standard = "netstandard2.0";
        var info = Restored(
            [new ReferenceInfo(ReferenceKinds.Framework, "NETStandard.Library", null, null, standard, true), Package("Logging"), Package("Logging", standard)],
            [
                Needs("Logging"),
                new PackageDependencyInfo(standard, "Logging", "1.0.0", ["Memory"]),
                new PackageDependencyInfo(standard, "Memory", "4.0.0", []),
                new PackageDependencyInfo(standard, "NETStandard.Library", "2.0.3", ["Platforms"]),
                new PackageDependencyInfo(standard, "Platforms", "1.1.0", []),
            ]) with { TargetFrameworks = [Net, standard] };

        Assert.Equal(0, PackageOrigins.Of(info, Net).Count);
        Assert.Equal([("Memory", "Logging"), ("Platforms", "NETStandard.Library")], PackageOrigins.Of(info, standard).Packages.Select(p => (p.Name, p.Origins.Single().Name)));

        // Solution Explorer: under the framework that has them, and only there.
        var frameworks = Dependencies(info).Children;
        Assert.DoesNotContain(frameworks.Single(n => n.Name == Net).Children, n => n.Name == "Transitive Packages");
        var transitive = frameworks.Single(n => n.Name == standard).Children.Single(n => n.Name == "Transitive Packages");
        Assert.Equal(transitive.Children[0].Id, SolutionTree.TransitivePackageId(info, "memory"));
        Assert.Null(SolutionTree.TransitivePackageId(info, "Logging"));
    }

    [Fact]
    public void Origins_read_short_in_a_row_and_whole_in_its_tooltip()
    {
        static PackageOrigin[] Of(params string[] names) => [.. names.Select(n => new PackageOrigin(n, null))];

        Assert.Null(PackageOriginText.Short([]));
        Assert.Null(PackageOriginText.From([]));
        Assert.Equal("A", PackageOriginText.Short(Of("A")));
        Assert.Equal("A, B", PackageOriginText.Short(Of("A", "B")));
        Assert.Equal("A and 2 more", PackageOriginText.Short(Of("A", "B", "C")));
        Assert.Equal("from A, B, C", PackageOriginText.From(Of("A", "B", "C")));
        Assert.Equal("Mail 1.0.0\nfrom A, B, C", PackageOriginText.Full(new TransitivePackageOrigins("Mail", "1.0.0", Of("A", "B", "C"))));
        Assert.Equal("Mail 1.0.0", PackageOriginText.Full(new TransitivePackageOrigins("Mail", "1.0.0", [])));
    }

    [Fact]
    public void Solution_Explorer_lists_them_after_the_packages_and_makes_them_when_they_show()
    {
        var info = Web();
        var groups = Dependencies(info).Children;

        Assert.Equal(["Packages", "Transitive Packages", "Projects"], groups.Select(g => g.Name));
        var group = groups[1];
        Assert.Equal("(4)", group.Detail);
        Assert.False(Assert.IsType<LazyNodes>(group.Children).IsMade, "a solution's trees are built on the UI thread");

        var text = group.Children.Single(n => n.Name == "Shared.Text");
        Assert.Equal((ExplorerNodeKind.TransitivePackage, "(1.0.0)", "Logging, Contoso.Services", info.Path), (text.Kind, text.Detail, text.Source, text.ProjectPath));
        Assert.Equal("Shared.Text 1.0.0\nfrom Logging, Contoso.Services", text.Tip);
        Assert.Equal(SolutionTree.TransitivePackageId(info, "Shared.Text"), text.Id);
        Assert.False(Assert.IsType<LazyNodes>(text.Children).IsMade);

        // Under it, the way to it, whose nodes have ids of their own.
        Assert.Equal([("Logging", null), ("Contoso.Services", Csproj("Contoso.Services"))], text.Children.Select(c => (c.Name, c.Path)));
        var last = text.Children[1].Children.Single().Children.Single();
        Assert.Equal(("Shared.Text", ExplorerNodeKind.PackagePathStep), (last.Name, last.Kind));
        Assert.Empty(last.Children);
        static IEnumerable<string> Ids(ExplorerNode n) => n.Children.SelectMany(Ids).Prepend(n.Id);
        Assert.Equal(Ids(group).Count(), Ids(group).Distinct().Count());
    }

    [Fact]
    public void A_project_that_gets_no_other_packages_has_no_list()
    {
        Assert.Equal(["Packages"], Dependencies(Restored([Package("Logging")], [Needs("Logging")])).Children.Select(g => g.Name));
    }
}
