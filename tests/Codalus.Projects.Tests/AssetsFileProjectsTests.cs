using Codalus.Projects.Host;

namespace Codalus.Projects.Tests;

/// <summary>The referenced projects of a restore's graph, which say where a project's transitive packages come from.</summary>
public sealed class AssetsFileProjectsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-assets-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Projects_come_with_their_files_and_what_each_needs()
    {
        var file = Path.Combine(_root, "Web", "obj", "project.assets.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """
            {
              "version": 3,
              "targets": {
                "net10.0": {
                  "Dapper/2.1.0": { "type": "package" },
                  "Contoso.Data/1.0.0": { "type": "project", "dependencies": { "Dapper": "2.1.0", "Contoso.Shared": "1.0.0", "Pruned": "1.0.0" } },
                  "Contoso.Shared/1.0.0": { "type": "project" },
                  "Contoso.Lost/1.0.0": { "type": "project" }
                },
                "net10.0/linux-x64": { "Dapper/2.1.0": { "type": "package" } }
              },
              "libraries": {
                "Dapper/2.1.0": { "type": "package", "path": "dapper/2.1.0" },
                "Contoso.Data/1.0.0": { "type": "project", "path": "../Data/Contoso.Data.csproj", "msbuildProject": "../Data/Contoso.Data.csproj" },
                "Contoso.Shared/1.0.0": { "type": "project", "path": "../Shared/Contoso.Shared.csproj" }
              }
            }
            """);

        var projects = AssetsFile.TryLoad(file, [])!.Projects("net10.0", Path.Combine(_root, "Web")).ToList();

        // Contoso.Lost has no library entry (a half-written file): it's left out rather than given a made-up path.
        Assert.Equal(["Contoso.Data", "Contoso.Shared"], projects.Select(p => p.Name));
        Assert.Equal(Path.Combine(_root, "Data", "Contoso.Data.csproj"), projects[0].Path);
        Assert.Equal(["Dapper", "Contoso.Shared"], projects[0].Dependencies); // what NuGet pruned isn't in the graph
        Assert.Equal("net10.0", projects[0].TargetFramework);
        Assert.Empty(projects[1].Dependencies);
    }
}
