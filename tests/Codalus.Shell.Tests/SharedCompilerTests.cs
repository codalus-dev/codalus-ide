using System.Reflection;
using System.Text.Json.Nodes;

namespace Codalus.Shell.Tests;

/// <summary>
/// C# Interactive and T4 are published into the C# language service's folder, <c>lshost/</c>, to share its one copy of
/// the compiler (ADR 0140). That holds only while the three hosts take the same version of every assembly they have in
/// common: otherwise the last one copied wins and the others load an assembly they weren't built against.
/// </summary>
public sealed class SharedCompilerTests
{
    [Fact]
    public void The_hosts_in_lshost_take_the_same_version_of_every_library_they_share()
    {
        var repo = typeof(SharedCompilerTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string configuration = output.Parent!.Name, framework = output.Name;

        Dictionary<string, string> Libraries(string project, string app)
        {
            var deps = Path.Combine(repo, "src", project, "bin", configuration, framework, app + ".deps.json");
            Assert.True(File.Exists(deps), deps + " wasn't built.");
            var libraries = JsonNode.Parse(File.ReadAllText(deps))!["libraries"]!.AsObject();
            return libraries.Select(l => l.Key.Split('/')).ToDictionary(k => k[0], k => k[1], StringComparer.OrdinalIgnoreCase);
        }

        var languageService = Libraries("Codalus.LanguageServices.Host", "codalus-lshost");
        Assert.Contains("Microsoft.CodeAnalysis.CSharp", languageService.Keys);
        foreach (var (project, app) in new[] { ("Codalus.Interactive.Host", "codalus-replhost"), ("Codalus.TextTemplating.Host", "codalus-t4host") })
        {
            var host = Libraries(project, app);
            Assert.Contains("Microsoft.CodeAnalysis.CSharp", host.Keys);
            var parted = host.Where(l => languageService.TryGetValue(l.Key, out var version) && version != l.Value)
                .Select(l => $"{l.Key}: {app} {l.Value}, codalus-lshost {languageService[l.Key]}");
            Assert.Empty(parted);
        }
    }
}
