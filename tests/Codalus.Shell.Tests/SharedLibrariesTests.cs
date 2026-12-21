using System.Reflection;
using System.Text.Json.Nodes;

namespace Codalus.Shell.Tests;

/// <summary>
/// Hosts that share their libraries (ADR 0140) take the same version of every library they have in common: C# Interactive
/// and T4 are published into the C# language service's folder, <c>lshost/</c>, for its one copy of the compiler (the last
/// one copied would win, and the others would load an assembly they weren't built against); the data host loads the
/// Cloud and NoSQL part, whose files that <c>datahost/</c> has are left out of <c>datahost-cloud/</c>, so the host's
/// copy is the one it gets.
/// </summary>
public sealed class SharedLibrariesTests
{
    [Fact]
    public void The_hosts_in_lshost_take_the_same_version_of_every_library_they_share()
    {
        var languageService = Libraries("Codalus.LanguageServices.Host", "codalus-lshost");
        Assert.Contains("Microsoft.CodeAnalysis.CSharp", languageService.Keys);
        foreach (var (project, app) in new[] { ("Codalus.Interactive.Host", "codalus-replhost"), ("Codalus.TextTemplating.Host", "codalus-t4host") })
        {
            var host = Libraries(project, app);
            Assert.Contains("Microsoft.CodeAnalysis.CSharp", host.Keys);
            Assert.Empty(Parted(host, app, languageService, "codalus-lshost"));
        }
    }

    [Fact]
    public void The_data_hosts_cloud_part_takes_the_hosts_version_of_every_library_they_share()
    {
        var host = Libraries("Codalus.Data.Host", "codalus-datahost");
        var cloud = Libraries("Codalus.Data.Cloud", "Codalus.Data.Cloud");
        Assert.Contains("MongoDB.Driver", cloud.Keys);
        Assert.DoesNotContain("MongoDB.Driver", host.Keys);
        Assert.Contains("Npgsql", host.Keys);
        Assert.Empty(Parted(cloud, "Codalus.Data.Cloud", host, "codalus-datahost"));
    }

    private static IEnumerable<string> Parted(Dictionary<string, string> libraries, string app, Dictionary<string, string> other, string otherApp) =>
        libraries.Where(l => other.TryGetValue(l.Key, out var version) && version != l.Value)
            .Select(l => $"{l.Key}: {app} {l.Value}, {otherApp} {other[l.Key]}");

    /// <summary>The libraries a project's build lists in its deps.json, by name, with their versions.</summary>
    private static Dictionary<string, string> Libraries(string project, string app)
    {
        var repo = typeof(SharedLibrariesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var deps = Path.Combine(repo, "src", project, "bin", output.Parent!.Name, output.Name, app + ".deps.json");
        Assert.True(File.Exists(deps), deps + " wasn't built.");
        var libraries = JsonNode.Parse(File.ReadAllText(deps))!["libraries"]!.AsObject();
        return libraries.Select(l => l.Key.Split('/')).ToDictionary(k => k[0], k => k[1], StringComparer.OrdinalIgnoreCase);
    }
}
