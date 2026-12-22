using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Components;

/// <summary>
/// A workload (issue #821, ADR 0140): a part of Codalus IDE that only some users need, which packages don't carry. It is
/// a component of ADR 0119's kind, one per platform (<see cref="Workloads.ComponentId"/>): a release asset whose one top
/// folder holds the workload's host folders, as they are next to the shell in a build that carries them.
/// </summary>
/// <param name="Id">Its id, stable across versions: <c>data</c>, <c>data-cloud</c>, <c>maui</c>, <c>profiling</c>, <c>godot</c>, <c>vb</c>. (<c>desktop</c>, the Windows
/// desktop designers, and <c>t4</c>, T4 text templates, were ones until they went back into the packages.)</param>
/// <param name="Folders">The folders it takes out of the package: the hosts' folders next to the shell.</param>
public sealed record Workload(string Id, IReadOnlyList<string> Folders)
{
    /// <summary>Its name, as the setup, the Components window and the download question show it.</summary>
    public string Name => Id switch
    {
        Workloads.Data => Localizer.Get("msg.workloads.data", "Data"),
        Workloads.DataCloud => Localizer.Get("msg.workloads.dataCloud", "Cloud and NoSQL databases"),
        Workloads.Maui => Localizer.Get("msg.workloads.maui", ".NET MAUI"),
        Workloads.Profiling => Localizer.Get("msg.workloads.profiling", "Profiling and diagnostics"),
        Workloads.Godot => Localizer.Get("msg.workloads.godot", "Godot"),
        Workloads.VisualBasic => Localizer.Get("msg.workloads.visualBasic", "Visual Basic"),
        _ => Id,
    };

    /// <summary>What it brings, in one line.</summary>
    public string Description => Id switch
    {
        Workloads.Data => Localizer.Get("msg.workloads.dataSqlDescription", "The Database Explorer, query editors, table data and schema compare, for SQL Server, PostgreSQL, MySQL, SQLite, DuckDB and ClickHouse"),
        Workloads.DataCloud => Localizer.Get("msg.workloads.dataCloudDescription", "MongoDB, Redis, Cassandra, Cosmos DB, DynamoDB, Snowflake and Redshift in the Database Explorer, and Azure's and AWS's databases and sign-ins"),
        Workloads.Maui => Localizer.Get("msg.workloads.mauiDescription", "The .NET MAUI XAML Previewer, and the Live Visual Tree in MAUI apps"),
        Workloads.Profiling => Localizer.Get("msg.workloads.profilingDescription", "The Performance Profiler, Diagnostic Tools, counters, memory snapshots, dumps and the Requests window"),
        Workloads.Godot => Localizer.Get("msg.workloads.godotDescription", "GDScript editing: completion, checks and navigation in .gd and scene files"),
        Workloads.VisualBasic => Localizer.Get("msg.workloads.visualBasicDescription", "Visual Basic projects: completion, errors, refactorings, the Windows Forms designer and debugging expressions in .vb files"),
        _ => string.Empty,
    };

    /// <summary>The icon its card shows (a kind of the shell's icon set).</summary>
    public string IconKind => Id switch
    {
        Workloads.Data => "database",
        Workloads.DataCloud => "cloud",
        Workloads.Maui => "template-mobile",
        Workloads.Profiling => "gauge",
        Workloads.Godot => "games",
        Workloads.VisualBasic => "file-code",
        _ => "package",
    };

    /// <summary>
    /// The group its card is listed under: <see cref="Workloads.AppsGroup"/> for the kinds of apps and games it builds,
    /// <see cref="Workloads.ToolsGroup"/> for the tools it adds.
    /// </summary>
    public string Group => Id is Workloads.Maui or Workloads.Godot or Workloads.VisualBasic ? Workloads.AppsGroup : Workloads.ToolsGroup;

    /// <summary>What uses it, as the download question starts: "… needs the Data workload (36 MB)".</summary>
    public string Purpose => Id switch
    {
        Workloads.Data => Localizer.Get("msg.workloads.dataPurpose", "The Database Explorer"),
        Workloads.DataCloud => Localizer.Get("msg.workloads.dataCloudPurpose", "Connecting to cloud and NoSQL databases"),
        Workloads.Maui => Localizer.Get("msg.workloads.mauiPurpose", "The .NET MAUI XAML Previewer"),
        Workloads.Profiling => Localizer.Get("msg.workloads.profilingPurpose", "Profiling and diagnostics"),
        Workloads.Godot => Localizer.Get("msg.workloads.godotPurpose", "GDScript editing"),
        Workloads.VisualBasic => Localizer.Get("msg.workloads.visualBasicPurpose", "Opening Visual Basic projects"),
        _ => Id,
    };
}

/// <summary>
/// The workloads (issue #821, ADR 0140) and where their hosts are. A host is looked for next to the shell first (a
/// source build, <c>dotnet publish</c>, and installs from before 1.5 carry every workload), then in the workload this
/// installation downloaded (<see cref="Downloads"/>). The shell asks for a missing one before a feature starts its host
/// (<see cref="Ensure"/>); without one, the host isn't found and the feature says so, as it did before.
/// </summary>
public static class Workloads
{
    public const string Data = "data";

    /// <summary>The NoSQL engines, the cloud warehouses and Azure's and AWS's sign-ins: the data host's part in <c>datahost-cloud/</c>, which needs Data's host.</summary>
    public const string DataCloud = "data-cloud";
    public const string Maui = "maui";
    public const string Profiling = "profiling";
    public const string Godot = "godot";

    /// <summary>Roslyn's Visual Basic: the C# language host's part in <c>lshost-vb/</c>, which it loads when it's there.</summary>
    public const string VisualBasic = "vb";

    /// <summary>The group of the workloads for kinds of apps and games, and languages (.NET MAUI, Godot, Visual Basic).</summary>
    public const string AppsGroup = "apps";

    /// <summary>The group of the workloads that add tools (Data, Cloud and NoSQL databases, Profiling and diagnostics).</summary>
    public const string ToolsGroup = "tools";

    /// <summary>Every workload, in the order the setup and the Components window list them.</summary>
    public static IReadOnlyList<Workload> All { get; } =
    [
        new(Data, ["datahost"]),
        new(DataCloud, ["datahost-cloud"]),
        new(Maui, ["mauipreviewer"]),
        new(Profiling, ["diaghost"]),
        new(Godot, ["gdscripthost"]),
        new(VisualBasic, ["lshost-vb"]),
    ];

    /// <summary>The workload with <paramref name="id"/>, or null.</summary>
    public static Workload? Find(string id) => All.FirstOrDefault(w => w.Id == id);

    /// <summary>The workload a host folder belongs to (<c>datahost</c> → Data), or null for a folder every package carries.</summary>
    public static Workload? OfFolder(string folder) => All.FirstOrDefault(w => w.Folders.Contains(folder, StringComparer.Ordinal));

    /// <summary>A workload's component id in <c>components.json</c> (ADR 0119): <c>workload-data</c>.</summary>
    public static string ComponentId(string workload) => "workload-" + workload;

    /// <summary>The workload a component id names, or null when it isn't a workload's.</summary>
    public static Workload? OfComponent(string componentId) =>
        componentId.StartsWith("workload-", StringComparison.Ordinal) ? Find(componentId["workload-".Length..]) : null;

    /// <summary>
    /// This installation's downloads (the shell sets them at its start): where a downloaded workload is. Null in tests
    /// and tools that don't download, which find the hosts next to the shell only.
    /// </summary>
    public static ComponentDownloads? Downloads { get; set; }

    /// <summary>
    /// Asks for a workload that isn't here and downloads it (the shell sets it at its start): the workload's id, then
    /// the cancellation. Returns when the workload is here, was declined or couldn't be had; the host's lookup then says
    /// which. Null: nothing is asked (tests, and tools without a shell).
    /// </summary>
    public static Func<string, CancellationToken, Task>? Ensure { get; set; }

    /// <summary>
    /// A host folder: next to the shell when it is there (and for a folder of no workload), else the downloaded
    /// workload's. A workload that is neither here nor downloaded gives the folder next to the shell, which has no host.
    /// </summary>
    public static string HostFolder(string folder)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, folder);
        if (Directory.Exists(beside) || OfFolder(folder) is not { } workload)
        {
            return beside;
        }

        return Downloads?.Installed(ComponentId(workload.Id)) is { } root && Path.Combine(root, folder) is var downloaded && Directory.Exists(downloaded)
            ? downloaded
            : beside;
    }

    /// <summary>Whether the package carries a workload: every folder of it is next to the shell (a build from source, or before 1.5).</summary>
    public static bool IsCarried(Workload workload) =>
        workload.Folders.All(f => Directory.Exists(Path.Combine(AppContext.BaseDirectory, f)));

    /// <summary>Whether a workload is here: next to the shell (every folder of it), or downloaded.</summary>
    public static bool IsInstalled(Workload workload) =>
        IsCarried(workload) || Downloads?.Installed(ComponentId(workload.Id)) is not null;

    /// <summary>
    /// The workloads this installation downloads (the setup's and the Workloads and Components window's): this OS's, that
    /// its <c>components.json</c> names and the package doesn't carry. None for a build that carries them all.
    /// </summary>
    public static IReadOnlyList<Workload> Offered => [.. All.Where(w => IsOffered(w.Id) && !IsCarried(w))];

    /// <summary>A workload's download size in bytes, from <c>components.json</c> (0 when it isn't named).</summary>
    public static long DownloadSize(string workload) => Downloads?.Find(ComponentId(workload))?.Size ?? 0;

    /// <summary>A size as the setup and the window show it: "75 MB", at least 1 MB.</summary>
    public static string SizeText(long bytes) =>
        Localizer.Format("msg.workloads.size", "{0} MB", Math.Max(1, (bytes + (512 * 1024)) / (1024 * 1024)).ToString(System.Globalization.CultureInfo.CurrentCulture));

    /// <summary>Whether this installation can download a workload that isn't here: its <c>components.json</c> names it.</summary>
    public static bool IsOffered(string workload) => Downloads?.Offers(ComponentId(workload)) == true;

    /// <summary>Whether a feature of a workload can run: it is here, or can be downloaded.</summary>
    public static bool IsAvailable(string workload) => Find(workload) is { } w && (IsInstalled(w) || IsOffered(workload));

    /// <summary>
    /// What a feature says when its workload's host isn't here: that the workload wasn't downloaded, and where to get
    /// it, when this installation offers it; else <paramref name="otherwise"/> (a build without the host).
    /// </summary>
    public static string MissingMessage(string workload, string otherwise) =>
        IsOffered(workload) && Find(workload) is { } w
            ? Localizer.Format("msg.workloads.notDownloaded", "The {0} workload isn't downloaded: download it from Tools → Workloads and Components.", w.Name)
            : otherwise;

    /// <summary>Asks for the workload (<see cref="Ensure"/>) when it isn't here; nothing when it is, or nothing asks.</summary>
    public static Task EnsureAsync(string workload, CancellationToken cancellationToken) =>
        Find(workload) is { } w && !IsInstalled(w) && Ensure is { } ensure ? ensure(workload, cancellationToken) : Task.CompletedTask;
}

/// <summary>
/// The workloads the user agreed to (ADR 0140), in the state folder's <c>workloads.json</c>: those picked at setup,
/// downloaded from Tools → Workloads and Components or at a feature's question, and those kept at the choice a folder used
/// before 1.5 is shown (Choose Workloads, every workload checked, as its IDE carried them all). One of them that isn't
/// here is downloaded without asking again. No file: the choice wasn't made yet (the first start of 1.5).
/// The file also lists the workloads the user has been offered (<c>seen</c>): one a later version adds isn't in it, so
/// that version shows Choose Workloads again with it marked New.
/// </summary>
public static class WorkloadChoices
{
    public const string FileName = "workloads.json";

    /// <summary>
    /// The workloads 1.5 shipped with: a file written before <c>seen</c> was recorded had been offered these, so only a
    /// workload added after them is new to it.
    /// </summary>
    public static IReadOnlyList<string> FirstWorkloads { get; } =
        [Workloads.Data, Workloads.Maui, Workloads.Profiling, Workloads.Godot, "t4", "desktop"]; // t4 and desktop: back in the packages

    /// <summary>The ids agreed to, or null when the file isn't there (or can't be read: the choice is made again).</summary>
    public static IReadOnlyList<string>? Read(string stateFolder) => Load(stateFolder)?.Agreed;

    /// <summary>
    /// The ids the user has been offered, or null when the file isn't there; <see cref="FirstWorkloads"/> for a file
    /// written before they were recorded.
    /// </summary>
    public static IReadOnlyList<string>? ReadSeen(string stateFolder) => Load(stateFolder)?.Seen;

    private static (IReadOnlyList<string> Agreed, IReadOnlyList<string> Seen)? Load(string stateFolder)
    {
        var path = Path.Combine(stateFolder, FileName);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            return (Ids(root, "agreed") ?? [], Ids(root, "seen") ?? FirstWorkloads);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }

        static IReadOnlyList<string>? Ids(System.Text.Json.JsonElement root, string name) =>
            root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(name, out var array) && array.ValueKind == System.Text.Json.JsonValueKind.Array
                ? [.. array.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!)]
                : null;
    }

    /// <summary>
    /// Writes the ids agreed to, and those offered (<paramref name="seen"/>, added to the ones recorded; with none recorded,
    /// every workload of this version), each in <see cref="Workloads.All"/>'s order, once.
    /// </summary>
    public static void Write(string stateFolder, IEnumerable<string> agreed, IEnumerable<string>? seen = null)
    {
        Directory.CreateDirectory(stateFolder);
        var seenBefore = ReadSeen(stateFolder) ?? [.. Workloads.All.Select(w => w.Id)];
        var path = Path.Combine(stateFolder, FileName);
        using (var stream = File.Create(path + ".tmp"))
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream, new System.Text.Json.JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteIds("agreed", agreed);
            WriteIds("seen", seenBefore.Concat(seen ?? []));
            writer.WriteEndObject();

            void WriteIds(string name, IEnumerable<string> ids)
            {
                writer.WriteStartArray(name);
                foreach (var id in ids.Distinct(StringComparer.Ordinal).OrderBy(id => Workloads.All.ToList().FindIndex(w => w.Id == id) is var i and >= 0 ? i : int.MaxValue))
                {
                    writer.WriteStringValue(id);
                }

                writer.WriteEndArray();
            }
        }

        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Adds <paramref name="id"/> to the ids agreed to (the file is made when it isn't there).</summary>
    public static void Add(string stateFolder, string id) => Write(stateFolder, [.. Read(stateFolder) ?? [], id]);

    /// <summary>Takes <paramref name="id"/> out of the ids agreed to (the Workloads and Components window).</summary>
    public static void Remove(string stateFolder, string id) => Write(stateFolder, (Read(stateFolder) ?? []).Where(i => i != id));
}
