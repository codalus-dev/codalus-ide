using Codalus.Workbench.Components;

namespace Codalus.Workbench.Tests;

[CollectionDefinition(nameof(WorkloadsTests), DisableParallelization = true)]
public sealed class WorkloadsTestsAlone;

/// <summary>The workloads (issue #821, ADR 0140): where their hosts are, what a feature asks for, and the choices kept.</summary>
[Collection(nameof(WorkloadsTests))]
public sealed class WorkloadsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-workloads-").FullName;

    public void Dispose()
    {
        Workloads.Downloads = null;
        Workloads.Ensure = null;
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Ids_and_component_ids_map_both_ways()
    {
        Assert.Equal("workload-data", Workloads.ComponentId(Workloads.Data));
        Assert.Equal(Workloads.Godot, Workloads.OfComponent("workload-godot")?.Id);
        Assert.Null(Workloads.OfComponent("remote-hosts"));
        Assert.Null(Workloads.OfComponent("workload-nothing"));
        Assert.Equal(Workloads.Data, Workloads.OfFolder("datahost")?.Id);
        Assert.Equal(Workloads.DataCloud, Workloads.OfFolder("datahost-cloud")?.Id); // the NoSQL engines and cloud warehouses, apart from the SQL ones
        Assert.Null(Workloads.OfFolder("lshost"));
        Assert.Equal(Workloads.VisualBasic, Workloads.OfFolder("lshost-vb")?.Id); // the C# host's Visual Basic

        // The Windows desktop designers are in every Windows package again: no workload of their own (0.3 MB wasn't worth a question).
        Assert.Null(Workloads.OfFolder("wpfpreviewer"));
        Assert.Null(Workloads.OfFolder("winformsdesigner"));
        Assert.Null(Workloads.Find("desktop"));

        // So are T4 text templates and C# Interactive, in the C# language service's folder with its one copy of the compiler.
        Assert.Null(Workloads.OfFolder("t4host"));
        Assert.Null(Workloads.Find("t4"));
        Assert.All(Workloads.All, w => Assert.NotEqual(w.Id, w.Name));
    }

    [Fact]
    public void A_downloaded_workload_is_where_its_hosts_are_found()
    {
        using var downloads = Downloads(out var folder);
        Workloads.Downloads = downloads;

        // Not downloaded yet: offered, so its feature can start (it asks), and its host is looked for next to the shell.
        var godot = Workloads.Find(Workloads.Godot)!;
        Assert.False(Workloads.IsInstalled(godot));
        Assert.True(Workloads.IsOffered(Workloads.Godot));
        Assert.True(Workloads.IsAvailable(Workloads.Godot));
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "gdscripthost"), Workloads.HostFolder("gdscripthost"));
        Assert.Contains("Godot", Workloads.MissingMessage(Workloads.Godot, "not found"), StringComparison.Ordinal);
        Assert.Contains("Tools → Workloads and Components", Workloads.MissingMessage(Workloads.Godot, "not found"), StringComparison.Ordinal);

        // Downloaded: its folder in the components' cache.
        Directory.CreateDirectory(Path.Combine(folder, "gdscripthost"));
        Assert.True(Workloads.IsInstalled(godot));
        Assert.Equal(Path.Combine(folder, "gdscripthost"), Workloads.HostFolder("gdscripthost"));

        // A folder of no workload is always next to the shell; a workload this installation doesn't offer says what it did.
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "lshost"), Workloads.HostFolder("lshost"));
        Assert.False(Workloads.IsOffered(Workloads.Data));
        Assert.Equal("not found", Workloads.MissingMessage(Workloads.Data, "not found"));
    }

    [Fact]
    public void Without_downloads_nothing_is_offered_or_asked()
    {
        Assert.False(Workloads.IsOffered(Workloads.Profiling));
        Assert.Equal("the old message", Workloads.MissingMessage(Workloads.Profiling, "the old message"));
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "diaghost"), Workloads.HostFolder("diaghost"));
        Assert.True(Workloads.EnsureAsync(Workloads.Profiling, CancellationToken.None).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_feature_asks_for_its_workload_only_when_it_is_not_here()
    {
        using var downloads = Downloads(out var folder);
        Workloads.Downloads = downloads;
        var asked = new List<string>();
        Workloads.Ensure = (id, _) =>
        {
            asked.Add(id);
            Directory.CreateDirectory(Path.Combine(folder, "gdscripthost"));
            return Task.CompletedTask;
        };

        await Workloads.EnsureAsync(Workloads.Godot, CancellationToken.None);
        await Workloads.EnsureAsync(Workloads.Godot, CancellationToken.None);
        Assert.Equal([Workloads.Godot], asked);
    }

    [Fact]
    public void Choices_are_kept_in_the_state_folder()
    {
        var state = Path.Combine(_root, "state");
        Assert.Null(WorkloadChoices.Read(state));

        WorkloadChoices.Write(state, []);
        Assert.Equal([], WorkloadChoices.Read(state));

        WorkloadChoices.Add(state, Workloads.Godot);
        WorkloadChoices.Add(state, Workloads.Data);
        WorkloadChoices.Add(state, Workloads.Godot);
        Assert.Equal([Workloads.Data, Workloads.Godot], WorkloadChoices.Read(state)); // Workloads.All's order, each once

        WorkloadChoices.Remove(state, Workloads.Data);
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(state));

        // A file that can't be read is a choice not made yet: the next start makes it again.
        File.WriteAllText(Path.Combine(state, WorkloadChoices.FileName), "{ not json");
        Assert.Null(WorkloadChoices.Read(state));
    }

    [Fact]
    public void Choices_remember_the_workloads_offered_so_a_later_one_is_new()
    {
        var state = Path.Combine(_root, "state");
        Assert.Null(WorkloadChoices.ReadSeen(state));

        // A file written before the offered ones were recorded was offered 1.5's workloads.
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, WorkloadChoices.FileName), """{ "agreed": ["godot"] }""");
        Assert.Equal(WorkloadChoices.FirstWorkloads, WorkloadChoices.ReadSeen(state));
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(state));

        // What is offered adds to what was; agreeing or removing keeps it.
        File.WriteAllText(Path.Combine(state, WorkloadChoices.FileName), """{ "agreed": [], "seen": ["data"] }""");
        WorkloadChoices.Add(state, Workloads.Godot);
        Assert.Equal([Workloads.Data], WorkloadChoices.ReadSeen(state));
        WorkloadChoices.Write(state, [Workloads.Godot], [Workloads.Godot, Workloads.Data]);
        Assert.Equal([Workloads.Data, Workloads.Godot], WorkloadChoices.ReadSeen(state));
        WorkloadChoices.Remove(state, Workloads.Godot);
        Assert.Equal([Workloads.Data, Workloads.Godot], WorkloadChoices.ReadSeen(state));
        Assert.Empty(WorkloadChoices.Read(state)!);

        // A file made without a choice (a feature's question before any) was offered every workload of this version.
        File.Delete(Path.Combine(state, WorkloadChoices.FileName));
        WorkloadChoices.Add(state, Workloads.Data);
        Assert.Equal(Workloads.All.Select(w => w.Id), WorkloadChoices.ReadSeen(state));
    }

    /// <summary>An installation whose <c>components.json</c> offers the Godot workload; <paramref name="folder"/> is where it unpacks.</summary>
    private ComponentDownloads Downloads(out string folder)
    {
        var index = Path.Combine(_root, "components.json");
        const string Asset = "codalus-workload-godot-1.5.0-test.tar.gz";
        File.WriteAllText(index, $$"""[{"id":"workload-godot","asset":"{{Asset}}","sha256":"{{new string('0', 64)}}","size":1048576,"url":"https://example.invalid/{{Asset}}"}]""");
        var downloads = new ComponentDownloads(Path.Combine(_root, "cache"), "1.5.0", indexPath: index);
        folder = Path.Combine(downloads.CacheFolder, ComponentDownloads.RelativeFolder(downloads.Find("workload-godot")!));
        return downloads;
    }
}
