using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The projects of one update are added to the workspace with their references to files and to each other. Set on a
/// project the solution has, each change of references has Roslyn check for a cycle and then keep what every project
/// depends on up to date, which grew with the square of the project count: the 1,000 projects of a solution opened
/// again took 9 s to reference each other.
/// </summary>
public sealed class ProjectsAddedTogetherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-added-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspaceManager _workspace = new();

    public void Dispose()
    {
        _workspace.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Projects_that_come_together_are_added_with_their_references_whatever_their_order()
    {
        Write("Lib/Greeter.cs", "namespace Lib; public static class Greeter { public static string Hello => \"hello\"; }");
        Write("Mid/Middle.cs", "namespace Mid; public static class Middle { public static string Hello => Lib.Greeter.Hello; }");
        Write("App/Program.cs", "namespace App; static class Program { static int Length => Mid.Middle.Hello.Length + Lib.Greeter.Hello.Length; }");

        // The one that references the others first: its references name projects the solution gets after it.
        _workspace.UpdateProjects([Project("App", ["Program.cs"], ["Mid", "Lib"]), Project("Lib", ["Greeter.cs"]), Project("Mid", ["Middle.cs"], ["Lib"])]);

        Assert.Equal(0, _workspace.ReferenceChanges);
        var solution = _workspace.CurrentSolution;
        var (app, mid, lib) = (ByName("App"), ByName("Mid"), ByName("Lib"));
        Assert.Equal([mid.Id, lib.Id], app.ProjectReferences.Select(r => r.ProjectId));
        Assert.Equal([lib.Id], mid.ProjectReferences.Select(r => r.ProjectId));
        Assert.Empty(lib.ProjectReferences);
        Assert.Equal([mid.Id, lib.Id], solution.GetProjectDependencyGraph().GetProjectsThatThisProjectDirectlyDependsOn(app.Id).OrderBy(id => id == mid.Id ? 0 : 1));
        Assert.Equal(new[] { app.Id, mid.Id }.ToHashSet(), solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(lib.Id).ToHashSet());

        // The framework's files are references of each, and none is a file where a project stands for it.
        Assert.All(solution.Projects, p => Assert.Contains(p.MetadataReferences.OfType<PortableExecutableReference>(), r => Path.GetFileName(r.FilePath) == "System.Runtime.dll"));
        Assert.DoesNotContain(app.MetadataReferences.OfType<PortableExecutableReference>(), r => Path.GetFileName(r.FilePath) is "Lib.dll" or "Mid.dll");
        foreach (var project in solution.Projects)
        {
            var compilation = await project.GetCompilationAsync(TestContext.Current.CancellationToken);
            Assert.Empty(compilation!.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        }

        Project ByName(string name) => solution.Projects.Single(p => p.Name == name);
    }

    [Fact]
    public void A_project_that_comes_later_changes_only_the_references_of_those_that_reference_it()
    {
        Write("Lib/Greeter.cs", "namespace Lib; public static class Greeter { }");
        Write("App/Program.cs", "namespace App; static class Program { }");
        Write("Other/Other.cs", "namespace Other; static class Empty { }");

        // App's reference to Lib is a file until Lib is loaded: it isn't built, so App has no reference for it yet.
        _workspace.UpdateProjects([Project("App", ["Program.cs"], ["Lib"]), Project("Other", ["Other.cs"])]);
        Assert.Equal(0, _workspace.ReferenceChanges);
        Assert.Empty(_workspace.CurrentSolution.Projects.Single(p => p.Name == "App").ProjectReferences);

        _workspace.UpdateProjects([Project("Lib", ["Greeter.cs"])]);
        var solution = _workspace.CurrentSolution;
        var lib = solution.Projects.Single(p => p.Name == "Lib");
        Assert.Equal([lib.Id], solution.Projects.Single(p => p.Name == "App").ProjectReferences.Select(r => r.ProjectId));
        Assert.Equal(1, _workspace.ReferenceChanges); // App's project references; Lib came with its own, Other kept its own

        // The same inputs again change nothing.
        _workspace.UpdateProjects([Project("App", ["Program.cs"], ["Lib"]), Project("Lib", ["Greeter.cs"])]);
        Assert.Equal(1, _workspace.ReferenceChanges);
    }

    [Fact]
    public void Projects_that_reference_each_other_in_a_circle_are_refused_as_before()
    {
        Write("A/A.cs", "namespace A; static class Empty { }");
        Write("B/B.cs", "namespace B; static class Empty { }");
        Write("C/C.cs", "namespace C; static class Empty { }");

        // Never valid in MSBuild. Added with such references, Roslyn would follow them without end; set afterwards,
        // its check refuses the one that closes the circle.
        Assert.Throws<InvalidOperationException>(() =>
            _workspace.UpdateProjects([Project("A", ["A.cs"], ["B"]), Project("B", ["B.cs"], ["C"]), Project("C", ["C.cs"], ["A"])]));
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private ProjectData Project(string name, string[] sources, string[]? projectReferences = null)
    {
        var directory = Path.Combine(_root, name);
        var output = Path.Combine(directory, "obj", name + ".dll");
        var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll");
        string[] arguments =
        [
            "/target:library", "/nullable:enable", $"/out:{output}",
            .. framework.Select(p => $"/reference:{p}"),
            .. (projectReferences ?? []).Select(r => $"/reference:{Path.Combine(_root, r, "obj", r + ".dll")}"),
            .. sources,
        ];
        return new ProjectData(Path.Combine(directory, name + ".csproj"), name, "C#", "net10.0", arguments, output, null,
            [.. (projectReferences ?? []).Select(r => Path.Combine(_root, r, r + ".csproj"))]);
    }
}
