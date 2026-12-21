using System.Text.Json.Nodes;

namespace Codalus.Tests;

/// <summary>
/// The stand-in kubectl (tests/Codalus.Kubectl.Fake, M79a) with a cluster of its own: a copy of its cluster.json in a
/// temporary folder, which the commands the IDE runs read and change. <see cref="Tool"/> is the command line for
/// <c>kubernetes.kubectl</c>; <see cref="Environment"/> the variables that point it at the copy.
/// </summary>
internal sealed class FakeKubectl : IDisposable
{
    public FakeKubectl()
    {
        Folder = Path.Combine(Path.GetTempPath(), "codalus-kubectl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Folder);
        ClusterFile = Path.Combine(Folder, "cluster.json");
        File.Copy(Path.Combine(Path.GetDirectoryName(Program)!, "cluster.json"), ClusterFile);
        LogFile = Path.Combine(Folder, "commands.log");
    }

    /// <summary>The stand-in's program, built next to this test project's (tests/&lt;project&gt;/bin/&lt;configuration&gt;/&lt;framework&gt;/).</summary>
    public static string Program
    {
        get
        {
            var framework = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var configuration = framework.Parent!;
            var tests = configuration.Parent!.Parent!.Parent!;
            return Path.Combine(tests.FullName, "Codalus.Kubectl.Fake", "bin", configuration.Name, framework.Name, "codalus-fake-kubectl.dll");
        }
    }

    public string Folder { get; }

    public string ClusterFile { get; }

    /// <summary>Each command line the stand-in ran, one per line.</summary>
    public string LogFile { get; }

    /// <summary><c>dotnet codalus-fake-kubectl.dll</c>.</summary>
    public IReadOnlyList<string> Tool => ["dotnet", Program];

    /// <summary>The setting's value: <see cref="Tool"/> as a command line.</summary>
    public string Setting => "dotnet \"" + Program + "\"";

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>
    {
        ["CODALUS_FAKE_KUBECTL_CLUSTER"] = ClusterFile,
        ["CODALUS_FAKE_KUBECTL_LOG"] = LogFile,
    };

    /// <summary>The command lines run so far.</summary>
    public IReadOnlyList<string> Commands => File.Exists(LogFile) ? File.ReadAllLines(LogFile) : [];

    /// <summary>The cluster as the stand-in left it.</summary>
    public JsonObject Cluster => JsonNode.Parse(File.ReadAllText(ClusterFile))!.AsObject();

    /// <summary>An object of a cluster (<c>kind-dev</c> by default) by kind and name, or null.</summary>
    public JsonObject? Find(string kind, string name, string cluster = "kind-dev") =>
        (Cluster["clusters"]![cluster]!["objects"] as JsonArray)!.OfType<JsonObject>()
            .FirstOrDefault(o => (string?)o["kind"] == kind && (string?)o["metadata"]?["name"] == name);

    /// <summary>Changes the cluster file (a test's setup).</summary>
    public void Edit(Action<JsonObject> edit)
    {
        var cluster = Cluster;
        edit(cluster);
        File.WriteAllText(ClusterFile, cluster.ToJsonString());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
