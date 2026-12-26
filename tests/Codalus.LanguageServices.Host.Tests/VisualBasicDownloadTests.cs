using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Components;
using Codalus.Workbench.Languages;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>The fixtures below set the workloads' downloads and question, which are static: one at a time.</summary>
[CollectionDefinition(nameof(VisualBasicDownloadsAlone), DisableParallelization = true)]
public sealed class VisualBasicDownloadsAlone;

/// <summary>
/// samples/VisualBasic opened where the Visual Basic workload (ADR 0140) is offered but not here: the C# service asks for
/// it (as the shell's C# service does) and is held at the question until a test answers it, by "downloading" the
/// workload's build into the downloads' folder.
/// </summary>
public class VisualBasicDownloadFixture : LanguageFixture
{
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-vb-workload-").FullName;
    private ComponentDownloads? _downloads;

    public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> Asked { get; } = [];

    protected override (string Sample, string Solution, int Projects) Sample => ("VisualBasic", "VisualBasic.slnx", 4);

    // The C# library only, until the workload is here.
    protected override int? HostProjects => 1;

    protected override void Prepare()
    {
        var index = Path.Combine(_root, "components.json");
        const string Asset = "codalus-workload-vb-1.5.0-test.tar.gz";
        System.IO.File.WriteAllText(index, $$"""[{"id":"workload-vb","asset":"{{Asset}}","sha256":"{{new string('0', 64)}}","size":20971520,"url":"https://example.invalid/{{Asset}}"}]""");
        _downloads = new ComponentDownloads(Path.Combine(_root, "cache"), "1.5.0", indexPath: index);
        var folder = Path.Combine(_downloads.CacheFolder, ComponentDownloads.RelativeFolder(_downloads.Find("workload-vb")!));
        Workloads.Downloads = _downloads;
        Workloads.Ensure = async (id, cancellationToken) =>
        {
            lock (Asked)
            {
                Asked.Add(id);
            }

            await Answer.Task.WaitAsync(cancellationToken);
            if (Downloads)
            {
                Download();
            }
        };
        Download = () => Copy(Codalus.Tests.VisualBasicWorkload.Folder, Path.Combine(folder, "lshost-vb"));
    }

    /// <summary>Whether the answer is Download (else Cancel).</summary>
    protected virtual bool Downloads => true;

    /// <summary>Puts the workload where the downloads keep it.</summary>
    public Action Download { get; private set; } = () => { };

    // As the shell's (ShellHost.WithVisualBasic): the workload's folder when it's here, else one that isn't there.
    protected override ProcessLaunchInfo? Launch() => base.Launch()! with
    {
        Environment = new Dictionary<string, string>
        {
            [Codalus.Tests.VisualBasicWorkload.EnvironmentVariable] = Workloads.HostFolder("lshost-vb") is var folder && Directory.Exists(folder) ? folder : Path.Combine(_root, "none"),
        },
    };

    protected override LanguageServiceDescriptor Describe(LanguageServiceDescriptor descriptor) => descriptor with
    {
        Workloads = new Dictionary<string, string>(StringComparer.Ordinal) { ["VB"] = Workloads.VisualBasic, ["vb"] = Workloads.VisualBasic },
    };

    protected override void Cleanup()
    {
        Workloads.Downloads = null;
        Workloads.Ensure = null;
        _downloads?.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            System.IO.File.Copy(file, to);
        }
    }
}

/// <summary>The same, with the question answered Cancel.</summary>
public sealed class VisualBasicDeclinedFixture : VisualBasicDownloadFixture
{
    protected override bool Downloads => false;
}

/// <summary>
/// The Visual Basic workload asked for by the solution's first Visual Basic project (ADR 0140), once, and the C# service
/// started again with it when it came, so the Visual Basic projects load without reopening the solution.
/// </summary>
[Collection(nameof(VisualBasicDownloadsAlone))]
public sealed class VisualBasicDownloadTests(VisualBasicDownloadFixture f) : IClassFixture<VisualBasicDownloadFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_visual_basic_project_asks_for_the_workload_and_loads_once_it_is_here()
    {
        await LanguageFixture.WaitUntilAsync(() => f.Asked.Count > 0, TimeSpan.FromSeconds(30));
        Assert.Equal(1, f.Languages.Status("csharp")?.Projects);

        f.Answer.SetResult();
        await LanguageFixture.WaitUntilAsync(
            () => f.Languages.Status("csharp") is { State: WorkspaceStates.Ready, Projects: 4 },
            TimeSpan.FromMinutes(2),
            () => $"{f.Languages.Status("csharp")}\n" + string.Join('\n', f.Log.ToList().TakeLast(20)));

        var program = f.File("VbConsole", "Program.vb");
        await f.OpenAsync(program);
        Assert.Contains(await f.Client.DocumentSymbolsAsync(DocumentUris.FromPath(program), Ct), s => s.Name == "Program");
        Assert.Equal([Workloads.VisualBasic], f.Asked); // once, though four projects and a .vb file came
    }
}

/// <summary>
/// The Visual Basic workload declined at its question, then downloaded from Tools → Workloads and Components (the shell
/// calls <c>WorkloadArrivedAsync</c> when a download ends): the C# service starts again with it all the same.
/// </summary>
[Collection(nameof(VisualBasicDownloadsAlone))]
public sealed class VisualBasicDeclinedTests(VisualBasicDeclinedFixture f) : IClassFixture<VisualBasicDeclinedFixture>
{
    [Fact]
    public async Task A_workload_downloaded_later_loads_the_visual_basic_projects_too()
    {
        await LanguageFixture.WaitUntilAsync(() => f.Asked.Count > 0, TimeSpan.FromSeconds(30));
        f.Answer.SetResult();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(1, f.Languages.Status("csharp")?.Projects); // declined: C# only

        // While a debug session's Hot Reload runs in the C# host, the host isn't taken from it (Windows nightly, run
        // 51880390047: Continue went on without the edit made at a breakpoint).
        var client = f.Languages.RunningClient("csharp");
        var held = await f.Languages.HoldWorkloadRestartsAsync(TestContext.Current.CancellationToken);
        f.Download();
        var arrived = f.Languages.WorkloadArrivedAsync(Workloads.VisualBasic);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(arrived.IsCompleted);
        Assert.Same(client, f.Languages.RunningClient("csharp"));

        held.Dispose();
        held.Dispose(); // once counts
        await arrived;
        Assert.NotSame(client, f.Languages.RunningClient("csharp"));
        await LanguageFixture.WaitUntilAsync(
            () => f.Languages.Status("csharp") is { State: WorkspaceStates.Ready, Projects: 4 },
            TimeSpan.FromMinutes(2),
            () => $"{f.Languages.Status("csharp")}\n" + string.Join('\n', f.Log.ToList().TakeLast(20)));
        Assert.Equal([Workloads.VisualBasic], f.Asked);
    }
}
