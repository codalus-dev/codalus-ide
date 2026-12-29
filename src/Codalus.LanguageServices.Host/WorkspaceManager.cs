using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host;

/// <summary>A Roslyn workspace whose solution is replaced wholesale by <see cref="WorkspaceManager"/>.</summary>
internal sealed class CodalusWorkspace(HostServices host) : Workspace(host, "Codalus")
{
    public void Replace(Solution solution) => SetCurrentSolution(solution);

}

/// <summary>
/// Owns the Roslyn solution (ADR 0005). Projects come from design-time builds (<see cref="ProjectData"/>) and are
/// updated as deltas, so unchanged projects keep their compilations. Open documents are authoritative: their text
/// comes from the editor. Files that belong to no loaded project go to a "Miscellaneous Files" project with
/// framework references only. Closed files are reloaded when they change on disk.
/// </summary>
internal sealed partial class WorkspaceManager : IDisposable
{
    private static readonly Lazy<HostServices> s_host = new(() => MefHostServices.Create(
        MefHostServices.DefaultAssemblies
            .Concat([typeof(Microsoft.CodeAnalysis.Completion.CompletionService).Assembly, Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features")])
            .Distinct()));

    private static readonly Lazy<MetadataReference[]> s_frameworkReferences = new(() =>
    {
        // Projects on the same .NET reference the same pack: they take these instead of reading it again.
        var references = FrameworkReferences(RuntimeEnvironment.GetRuntimeDirectory());
        ProjectLoader.Share(references);
        return references;
    });

    /// <summary>
    /// What Miscellaneous Files compiles against: the reference pack of the .NET in <paramref name="runtimeDirectory"/>
    /// (<see cref="ReferencePack"/>), as a project for it does, with the documentation next to each assembly. Else the
    /// host's own framework assemblies, which have no documentation: on a machine with the runtime only, and when the
    /// pack can't be read (an SDK update replacing it while the host starts, a broken link, a folder the user can't
    /// read), since the host must start anyway.
    /// </summary>
    internal static MetadataReference[] FrameworkReferences(string runtimeDirectory)
    {
        try
        {
            if (ReferencePack(runtimeDirectory) is { } pack
                && Open(Directory.GetFiles(pack, "*.dll").Order(StringComparer.Ordinal)) is var references
                && !references.Contains(null))
            {
                return [.. references.OfType<MetadataReference>()];
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // Its folders can't be listed: the runtime's assemblies, below.
        }

        // Files the runtime has loaded; one that still can't be opened is left out rather than failing the host.
        return [.. Open(((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll"))
            .OfType<MetadataReference>()];

        // In parallel (the cold start reads a few hundred files); null for a file that can't be read.
        static MetadataReference?[] Open(IEnumerable<string> paths) =>
            [.. paths.AsParallel().AsOrdered().Select(p =>
            {
                try
                {
                    return MetadataReference.CreateFromFile(p, documentation: DocumentationFiles.For(p, CultureInfo.CurrentUICulture));
                }
                catch (Exception ex) when (IsUnreadable(ex))
                {
                    return (MetadataReference?)null;
                }
            })];

        static bool IsUnreadable(Exception ex) => ex is IOException or UnauthorizedAccessException or BadImageFormatException;
    }

    /// <summary>
    /// The reference assemblies (<c>packs/Microsoft.NETCore.App.Ref/&lt;version&gt;/ref/net&lt;major.minor&gt;</c>) of the
    /// runtime in <paramref name="runtimeDirectory"/> (<c>shared/Microsoft.NETCore.App/&lt;version&gt;</c>) in the same
    /// .NET folder: those of its version, else the newest of its major version; null when there are none.
    /// </summary>
    internal static string? ReferencePack(string runtimeDirectory)
    {
        var runtime = new DirectoryInfo(Path.TrimEndingDirectorySeparator(runtimeDirectory));
        if (!FrameworkVersion.TryParse(runtime.Name, out var version)
            || runtime.Parent is not { Name: "Microsoft.NETCore.App", Parent: { Name: "shared", Parent: { } root } })
        {
            return null;
        }

        var packs = Path.Combine(root.FullName, "packs", "Microsoft.NETCore.App.Ref");
        if (!Directory.Exists(packs))
        {
            return null;
        }

        var candidates = Directory.EnumerateDirectories(packs)
            .Select(d => FrameworkVersion.TryParse(Path.GetFileName(d), out var v) ? v : null)
            .OfType<FrameworkVersion>()
            .Where(v => v.Major == version.Major)
            .OrderByDescending(v => v.Equals(version))
            .ThenByDescending(v => v);
        foreach (var candidate in candidates)
        {
            var folder = Path.Combine(packs, candidate.Text, "ref", $"net{candidate.Major}.{candidate.Minor}");
            if (File.Exists(Path.Combine(folder, "System.Runtime.dll")))
            {
                return folder;
            }
        }

        return null;
    }

    private readonly Lock _gate = new();
    private readonly CodalusWorkspace _workspace;
    private readonly ProjectLoader _loader = new();
    private readonly Dictionary<string, ProjectEntry> _projects = new(Paths.Comparer);
    private readonly Dictionary<string, OpenDocument> _open = new(Paths.Comparer);
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(Paths.Comparer);
    private readonly Dictionary<string, (FileSystemWatcher Watcher, HashSet<string> Names)> _configWatchers = new(Paths.Comparer);
    private readonly HashSet<string> _changedFiles = new(Paths.Comparer);
    private readonly Timer _reloadTimer;

    // Where the projects' analyzers are, and the wait after a file there changed: a build outside the IDE (a terminal's,
    // an agent's) says nothing, and writes several files.
    private readonly ConcurrentDictionary<string, bool> _analyzerFolders = new(Paths.Comparer);
    private readonly Timer _analyzerTimer;
    private readonly ProjectId _miscId = ProjectId.CreateNewId("Miscellaneous Files");

    public WorkspaceManager()
    {
        // Independent and both slow on a cold start: the framework references (Miscellaneous Files) and the MEF
        // composition of Roslyn's services. Load them in parallel.
        var references = Task.Run(() => s_frameworkReferences.Value);
        _workspace = new CodalusWorkspace(s_host.Value);
        _loader.Log += (_, message) => Log?.Invoke(this, message);
        _reloadTimer = new Timer(_ => ReloadChangedFiles());
        _analyzerTimer = new Timer(_ => RefreshAnalyzers());
        _workspace.Replace(_workspace.CurrentSolution.AddProject(ProjectInfo.Create(
            _miscId,
            VersionStamp.Create(),
            name: "Miscellaneous Files",
            assemblyName: "MiscellaneousFiles",
            language: LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview),
            metadataReferences: references.Result)));
    }

    public Solution CurrentSolution => _workspace.CurrentSolution;

    public ProjectId MiscellaneousProjectId => _miscId;

    /// <summary>
    /// The solution is still loading (more design-time builds are coming, M34b). Projects whose referenced projects
    /// haven't arrived yet and documents in Miscellaneous Files then get syntax diagnostics only: their semantic errors
    /// would be false (the missing projects' types).
    /// </summary>
    public bool Loading { get; private set; }

    /// <summary>Sets <see cref="Loading"/>; returns whether it changed.</summary>
    public bool SetLoading(bool loading)
    {
        lock (_gate)
        {
            if (Loading == loading)
            {
                return false;
            }

            Loading = loading;
            return true;
        }
    }

    private ImmutableHashSet<ProjectId> _incomplete = [];

    /// <summary>
    /// Whether a project references a project that isn't loaded, directly or through the projects it references: its
    /// compilation lacks types it will have once loading completes.
    /// </summary>
    public bool IsIncomplete(ProjectId project) => _incomplete.Contains(project);

    public int ProjectCount
    {
        get
        {
            lock (_gate)
            {
                return _projects.Count;
            }
        }
    }

    /// <summary>
    /// What this host was sent for a project and what of it it holds (failure messages): how many design-time builds
    /// reached it, the last one's arguments and references, how many of those are on disk now, and the metadata and
    /// project references applied. A Visual Basic project's workspace once had no references two minutes after the
    /// stop while the build host's inputs for it had 169 (DebugCodalusTests under load in WSL, docs/ci-flakes.md): this
    /// says whether the inputs with them never came, came without them, or came and weren't loaded. Null for a
    /// project that isn't loaded.
    /// </summary>
    public string? DescribeProject(string? projectPath)
    {
        if (projectPath is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (!_projects.TryGetValue(Path.GetFullPath(projectPath), out var entry) || entry.Parsed is not { } parsed)
            {
                return null;
            }

            var arguments = parsed.Data.Arguments.Length;
            var references = parsed.References.Count;
            var onDisk = parsed.References.Count(r => File.Exists(r.Path));
            var project = _workspace.CurrentSolution.GetProject(entry.Id);
            var metadata = project?.MetadataReferences.Count ?? 0;
            var projects = project?.ProjectReferences.Count() ?? 0;
            var ago = (DateTime.UtcNow - entry.Updated).TotalSeconds;
            var running = (DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds;
            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{entry.Updates} design-time build(s) received, the last {ago:0} s ago: {arguments} arguments, {references} references ({onDisk} on disk now); the workspace has {metadata} metadata and {projects} project references; this host has run {running:0} s and was sent {_updates} update(s) of projects");
        }
    }

    private int _generation;

    /// <summary>Changes whenever projects are added, updated or removed, or closed files change on disk (not for edits of open documents).</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>A loaded project as its key sees it (M34c): its design-time build and the projects it references.</summary>
    internal sealed record ProjectSnapshot(ProjectId Id, ProjectLoader.Parsed Parsed, IReadOnlyList<ProjectId> References);

    /// <summary>The keys of the loaded projects as they are now (M34c, <see cref="LanguageStateCache"/>).</summary>
    public ProjectKeys Keys()
    {
        lock (_gate)
        {
            return new ProjectKeys(
                _projects.Values.Where(e => e.Parsed is not null).ToDictionary(e => e.Id, e => new ProjectSnapshot(e.Id, e.Parsed!, [.. e.AppliedProjects.Select(r => r.ProjectId)])),
                _open.ToDictionary(o => o.Key, o => o.Value.Text, Paths.Comparer));
        }
    }

    /// <summary>The solution changed: projects were added, updated or removed (not raised for document edits).</summary>
    public event EventHandler? ProjectsChanged;

    /// <summary>Projects were given analyzers or source generators that a build made or rewrote (<see cref="RefreshAnalyzers"/>).</summary>
    public event EventHandler? AnalyzersReloaded;

    /// <summary>
    /// Closed files changed on disk and were read again, once for each batch the watcher gathered: documents, additional
    /// files and analyzer config files (an <c>.editorconfig</c>, which the C# host never has open).
    /// </summary>
    public event EventHandler<IReadOnlyList<string>>? FilesReloaded;

    public event EventHandler<string>? Log;

    private sealed class ProjectEntry(ProjectId id)
    {
        public ProjectId Id { get; } = id;

        public ProjectLoader.Parsed? Parsed { get; set; }

        public IReadOnlyList<MetadataReference> AppliedMetadata { get; set; } = [];

        public IReadOnlyList<ProjectReference> AppliedProjects { get; set; } = [];

        /// <summary>The target framework the solution has it for.</summary>
        public string? AppliedFramework { get; set; }

        /// <summary>How many design-time builds of it this host was sent, and when the last came (<see cref="DescribeProject"/>).</summary>
        public int Updates { get; set; }

        public DateTime Updated { get; set; }
    }

    private sealed record OpenDocument(int Version, SourceText Text, DocumentId? MiscId);

    // ------------------------------------------------------------------ projects

    private int _updates;

    /// <summary>How many times a project the solution already had was given other references (tests).</summary>
    internal int ReferenceChanges { get; private set; }

    public void UpdateProjects(IReadOnlyList<ProjectData> projects)
    {
        Interlocked.Increment(ref _updates);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan parsing = default, applying = default, referencing = default;

        // Where a slow load is, said while it runs: the C# host's projects/update once ran for minutes after a 15 s
        // report and nothing said whether it waited for the lock or for a project (the Data fixture, Windows CI, run
        // 41685545193, docs/ci-flakes.md). Once after 15 s, then every 30 s.
        var phase = "waiting for the workspace's lock";
        using var slow = new Timer(_ => Log?.Invoke(this, $"Loading {projects.Count} project(s) has taken {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:0} s so far: {Volatile.Read(ref phase)}."),
            null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));

        // The command lines are read in parallel and outside the lock (each a few ms, hundreds of them in a large
        // solution's first update), then applied in order: of a path given twice, the later counts. Parsing is the
        // wall time of the whole read.
        Volatile.Write(ref phase, $"reading {projects.Count} project(s)");
        var reading = System.Diagnostics.Stopwatch.GetTimestamp();
        var items = projects.Select(p => p with { Path = Path.GetFullPath(p.Path) }).ToArray();
        var read = new ProjectLoader.Parsed?[items.Length];
        var analyzers = new ProjectLoader.AnalyzerPass();
        if (items.Length > 1)
        {
            try
            {
                Parallel.For(0, items.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i => read[i] = _loader.Parse(items[i], analyzers));
            }
            catch (AggregateException ex) when (ex.InnerExceptions.Count > 0)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            }
        }
        else if (items.Length == 1)
        {
            read[0] = _loader.Parse(items[0], analyzers);
        }

        parsing = System.Diagnostics.Stopwatch.GetElapsedTime(reading);
        Volatile.Write(ref phase, "waiting for the workspace's lock");
        lock (_gate)
        {
            var solution = _workspace.CurrentSolution;

            // Every project of the update gets its inputs first: the references between them are then known before
            // one is added, and a new project is added with its own (below).
            var updated = new List<ProjectEntry>(items.Length);
            var seen = new HashSet<ProjectEntry>();
            for (var i = 0; i < items.Length; i++)
            {
                var (data, parsed) = (items[i], read[i]);
                var path = data.Path;
                if (parsed is null)
                {
                    continue;
                }

                if (!_projects.TryGetValue(path, out var entry))
                {
                    entry = new ProjectEntry(ProjectId.CreateNewId(data.Name));
                    _projects[path] = entry;
                }

                entry.Parsed = parsed;
                ForgetFramework(path, data.TargetFramework); // the solution has it now
                entry.Updates++;
                entry.Updated = DateTime.UtcNow;
                Watch(Path.GetDirectoryName(path)!);
                WatchConfigsAbove(Path.GetDirectoryName(path)!, parsed.AnalyzerConfigFiles);
                foreach (var analyzer in parsed.AnalyzerPaths)
                {
                    _analyzerFolders.TryAdd(Path.GetDirectoryName(analyzer)!, true);
                }

                if (seen.Add(entry))
                {
                    updated.Add(entry);
                }
            }

            Volatile.Write(ref phase, "the references between projects");
            var references = System.Diagnostics.Stopwatch.GetTimestamp();
            var computed = References();

            // A new project is added with its references. Set on a project the solution has, each change of a
            // project's references has Roslyn check for a cycle, which computes what the project depends on through
            // others and then keeps that up to date for every project at each later change: the 1,000 projects of a
            // solution opened again (ADR 0147: they arrive within seconds) took 9 s to reference each other. Where
            // the references would close a cycle, they are set as before, so that the check refuses them.
            //
            // TODO(issue): each project is still added by itself, which costs Roslyn a pass over the projects the
            // solution has (4 ms each at 1,000 projects, 4 s of such a load). Its way to add many at once is only
            // for a workspace without projects (Workspace.OnSolutionAdded), and this one always has Miscellaneous
            // Files.
            var withReferences = !Cyclic(computed);
            referencing = System.Diagnostics.Stopwatch.GetElapsedTime(references);
            foreach (var entry in updated)
            {
                Volatile.Write(ref phase, $"adding {entry.Parsed!.Data.Name}");
                var step = System.Diagnostics.Stopwatch.GetTimestamp();
                solution = Apply(solution, entry, entry.Parsed, withReferences ? computed[entry] : null);
                applying += System.Diagnostics.Stopwatch.GetElapsedTime(step);
            }

            Volatile.Write(ref phase, "the references between projects");
            references = System.Diagnostics.Stopwatch.GetTimestamp();
            solution = ApplyReferences(solution, computed);
            referencing += System.Diagnostics.Stopwatch.GetElapsedTime(references);
            Volatile.Write(ref phase, "the open documents");
            solution = ReconcileOpenDocuments(solution);
            _workspace.Replace(solution);
            _incomplete = Incomplete();
            Interlocked.Increment(ref _generation);
        }

        if (System.Diagnostics.Stopwatch.GetElapsedTime(started) is { TotalMilliseconds: > 1000 } elapsed)
        {
            Log?.Invoke(this, $"Loading {projects.Count} project(s) took {elapsed.TotalMilliseconds:0} ms (parsing {parsing.TotalMilliseconds:0}, "
                              + $"adding {applying.TotalMilliseconds:0}, references {referencing.TotalMilliseconds:0}).");
        }

        Volatile.Write(ref phase, "telling the features the projects changed");
        ProjectsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The analyzers and source generators a build made or rewrote since the projects were loaded replace what the
    /// projects had (#943): a generator the solution builds isn't there when a fresh clone opens, and a build doesn't
    /// send its projects again. Returns whether any did; <see cref="AnalyzersReloaded"/> says so too.
    /// </summary>
    public bool RefreshAnalyzers()
    {
        List<(ProjectEntry Entry, ProjectLoader.Parsed Parsed)> loaded;
        lock (_gate)
        {
            loaded = [.. _projects.Values.Where(e => e.Parsed is not null).Select(e => (e, e.Parsed!))];
        }

        // The files are looked at outside the lock.
        var pass = new ProjectLoader.AnalyzerPass();
        var changed = loaded
            .Select(p => (p.Entry, p.Parsed, Analyzers: _loader.Analyzers(p.Parsed.AnalyzerPaths, p.Parsed.Analyzers, pass)))
            .Where(p => !p.Analyzers.SequenceEqual(p.Parsed.Analyzers))
            .ToList();
        var applied = 0;
        if (changed.Count > 0)
        {
            lock (_gate)
            {
                var solution = _workspace.CurrentSolution;
                foreach (var (entry, parsed, analyzers) in changed)
                {
                    // Updated or removed meanwhile: a newer look at the same files than this one.
                    if (ReferenceEquals(entry.Parsed, parsed) && solution.ContainsProject(entry.Id))
                    {
                        entry.Parsed = parsed with { Analyzers = analyzers };
                        solution = solution.WithProjectAnalyzerReferences(entry.Id, analyzers);
                        applied++;
                    }
                }

                if (applied > 0)
                {
                    _workspace.Replace(solution);
                    Interlocked.Increment(ref _generation);
                }
            }
        }

        if (applied == 0)
        {
            if (FrameworkAnalyzersChanged(pass))
            {
                AnalyzersReloaded?.Invoke(this, EventArgs.Empty); // one that only another target framework uses
            }

            return false;
        }

        Log?.Invoke(this, $"Analyzers or source generators built since: {applied} project(s) take the new ones.");
        AnalyzersReloaded?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void RemoveProjects(IReadOnlyList<string> paths)
    {
        lock (_gate)
        {
            var solution = _workspace.CurrentSolution;
            foreach (var path in paths.Select(Path.GetFullPath))
            {
                ForgetFramework(path, null);
                if (_projects.Remove(path, out var entry))
                {
                    // Other projects drop their references to it first.
                    foreach (var dependent in solution.Projects.Where(p => p.ProjectReferences.Any(r => r.ProjectId == entry.Id)).ToList())
                    {
                        solution = solution.WithProjectReferences(dependent.Id, dependent.ProjectReferences.Where(r => r.ProjectId != entry.Id));
                    }

                    solution = solution.RemoveProject(entry.Id);
                }
            }

            foreach (var entry in _projects.Values)
            {
                entry.AppliedProjects = [.. entry.AppliedProjects.Where(r => solution.ContainsProject(r.ProjectId))];
            }

            solution = ApplyReferences(solution, References());
            solution = ReconcileOpenDocuments(solution);
            _workspace.Replace(solution);
            _incomplete = Incomplete();
            Interlocked.Increment(ref _generation);
        }

        ProjectsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The projects that reference a project that isn't loaded, directly or through other projects.</summary>
    private ImmutableHashSet<ProjectId> Incomplete()
    {
        var verdicts = new Dictionary<string, bool>(Paths.Comparer);
        bool Missing(string path)
        {
            if (verdicts.TryGetValue(path, out var known))
            {
                return known;
            }

            verdicts[path] = false; // a cycle (never valid in MSBuild) ends here
            var missing = !_projects.TryGetValue(path, out var entry) || entry.Parsed is null
                          || (entry.Parsed.Data.ProjectReferences ?? []).Any(Missing);
            verdicts[path] = missing;
            return missing;
        }

        return [.. _projects.Values.Where(e => e.Parsed is not null && (e.Parsed.Data.ProjectReferences ?? []).Any(Missing)).Select(e => e.Id)];
    }

    private Solution Apply(Solution solution, ProjectEntry entry, ProjectLoader.Parsed parsed, ProjectReferences? references)
    {
        var id = entry.Id;
        var data = parsed.Data;
        if (entry.AppliedFramework is { } framework && framework != data.TargetFramework && solution.ContainsProject(id))
        {
            // Switched to another target framework: added anew under its id, which the projects that reference it keep.
            // Updated, it kept its generators' run, which gives their files the paths of the framework it started for, so
            // the two frameworks' files had the same addresses (#943).
            solution = solution.RemoveProject(id);
            (entry.AppliedMetadata, entry.AppliedProjects) = ([], []);
        }

        entry.AppliedFramework = data.TargetFramework;
        if (solution.GetProject(id) is not { } project)
        {
            if (references is not null)
            {
                entry.AppliedMetadata = references.Metadata;
                entry.AppliedProjects = references.Projects;
            }

            return solution.AddProject(ProjectInfo.Create(
                    id,
                    VersionStamp.Create(),
                    data.Name,
                    parsed.AssemblyName,
                    ProjectLoader.RoslynLanguage(data.Language) ?? LanguageNames.CSharp,
                    filePath: data.Path,
                    outputFilePath: data.OutputPath,
                    compilationOptions: parsed.CompilationOptions,
                    parseOptions: parsed.ParseOptions,
                    documents: parsed.Sources.Select(s => SourceDocument(id, s.Path, s.Folders)),
                    projectReferences: references?.Projects,
                    metadataReferences: references?.Metadata,
                    analyzerReferences: parsed.Analyzers,
                    additionalDocuments: parsed.AdditionalFiles.Select(f => FileDocument(id, f)),
                    outputRefFilePath: data.OutputRefPath)
                .WithAnalyzerConfigDocuments(parsed.AnalyzerConfigFiles.Select(f => FileDocument(id, f)))
                .WithCompilationOutputInfo(default(CompilationOutputInfo).WithAssemblyPath(data.OutputPath)));
        }

        if (!Equals(project.CompilationOptions, parsed.CompilationOptions))
        {
            solution = solution.WithProjectCompilationOptions(id, parsed.CompilationOptions);
        }

        if (!Equals(project.ParseOptions, parsed.ParseOptions))
        {
            solution = solution.WithProjectParseOptions(id, parsed.ParseOptions);
        }

        if (project.AssemblyName != parsed.AssemblyName)
        {
            solution = solution.WithProjectAssemblyName(id, parsed.AssemblyName);
        }

        if (project.Name != data.Name)
        {
            solution = solution.WithProjectName(id, data.Name);
        }

        if (project.OutputFilePath != data.OutputPath)
        {
            solution = solution.WithProjectOutputFilePath(id, data.OutputPath);
        }

        if (project.CompilationOutputInfo.AssemblyPath != data.OutputPath)
        {
            // Hot Reload while debugging (M55) reads the build's assembly and PDB from here.
            solution = solution.WithProjectCompilationOutputInfo(id, project.CompilationOutputInfo.WithAssemblyPath(data.OutputPath));
        }

        if (project.OutputRefFilePath != data.OutputRefPath)
        {
            solution = solution.WithProjectOutputRefFilePath(id, data.OutputRefPath);
        }

        if (!project.AnalyzerReferences.SequenceEqual(parsed.Analyzers))
        {
            solution = solution.WithProjectAnalyzerReferences(id, parsed.Analyzers);
        }

        // Documents, additional files and .editorconfig files: add and remove by path.
        var sources = parsed.Sources.ToDictionary(s => s.Path, Paths.Comparer);
        solution = solution.RemoveDocuments([.. project.Documents.Where(d => d.FilePath is null || !sources.ContainsKey(d.FilePath)).Select(d => d.Id)]);
        var existing = project.Documents.Select(d => d.FilePath).OfType<string>().ToHashSet(Paths.Comparer);
        solution = solution.AddDocuments([.. parsed.Sources.Where(s => !existing.Contains(s.Path)).Select(s => SourceDocument(id, s.Path, s.Folders))]);

        var additional = parsed.AdditionalFiles.ToHashSet(Paths.Comparer);
        solution = solution.RemoveAdditionalDocuments([.. project.AdditionalDocuments.Where(d => d.FilePath is null || !additional.Contains(d.FilePath)).Select(d => d.Id)]);
        var existingAdditional = project.AdditionalDocuments.Select(d => d.FilePath).OfType<string>().ToHashSet(Paths.Comparer);
        solution = solution.AddAdditionalDocuments([.. parsed.AdditionalFiles.Where(f => !existingAdditional.Contains(f)).Select(f => FileDocument(id, f))]);

        var configs = parsed.AnalyzerConfigFiles.ToHashSet(Paths.Comparer);
        solution = solution.RemoveAnalyzerConfigDocuments([.. project.AnalyzerConfigDocuments.Where(d => d.FilePath is null || !configs.Contains(d.FilePath)).Select(d => d.Id)]);
        var existingConfigs = project.AnalyzerConfigDocuments.Select(d => d.FilePath).OfType<string>().ToHashSet(Paths.Comparer);
        return solution.AddAnalyzerConfigDocuments([.. parsed.AnalyzerConfigFiles.Where(f => !existingConfigs.Contains(f)).Select(f => FileDocument(id, f))]);
    }

    /// <summary>A project's references as its inputs give them: files, and the loaded projects among them.</summary>
    private sealed record ProjectReferences(List<MetadataReference> Metadata, List<ProjectReference> Projects);

    /// <summary>
    /// Metadata and project references of every project. A reference to another loaded project's output (or reference
    /// assembly) becomes a project reference; everything else is a file reference.
    /// </summary>
    private Dictionary<ProjectEntry, ProjectReferences> References() => References([.. _projects.Values.Where(e => e.Parsed is not null)], null);

    /// <summary>The references of <paramref name="loaded"/>'s projects to files and to each other, or of <paramref name="only"/> alone.</summary>
    private Dictionary<ProjectEntry, ProjectReferences> References(List<ProjectEntry> loaded, ProjectEntry? only)
    {
        var wanted = only is null ? loaded : [only];
        var outputs = new Dictionary<string, ProjectId>(Paths.Comparer);
        foreach (var entry in loaded)
        {
            if (entry.Parsed!.Data.OutputPath is { } output)
            {
                outputs[output] = entry.Id;
            }

            if (entry.Parsed.Data.OutputRefPath is { } refOutput)
            {
                outputs[refOutput] = entry.Id;
            }
        }

        // Projects reference hundreds of the same files: each file's timestamp is read once per call, not once per project
        // (M34b: a 96-project solution, updated a project at a time, spent a minute here).
        var files = new Dictionary<string, MetadataReference?>(Paths.Comparer);

        // Each file's reference is created in parallel first (0.9): reading hundreds of assemblies one at a time took 1.5 s
        // of a 94-project solution's load, the host's messages waiting behind it.
        var distinct = new HashSet<string>(Paths.Comparer);
        foreach (var entry in wanted)
        {
            foreach (var (path, properties) in entry.Parsed!.References)
            {
                if (properties == MetadataReferenceProperties.Assembly && !outputs.ContainsKey(path))
                {
                    distinct.Add(path);
                }
            }
        }

        var created = new System.Collections.Concurrent.ConcurrentDictionary<string, MetadataReference?>(Paths.Comparer);
        Parallel.ForEach(distinct, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
            path => created[path] = _loader.Metadata(path, MetadataReferenceProperties.Assembly));
        foreach (var (path, reference) in created)
        {
            files[path] = reference;
        }

        var computed = new Dictionary<ProjectEntry, ProjectReferences>(wanted.Count);
        foreach (var entry in wanted)
        {
            var metadata = new List<MetadataReference>();
            var projects = new List<ProjectReference>();

            // Referenced projects by assembly name: the reference may be the output of a target framework other than
            // the one loaded for that project (only the active framework is loaded, ADR 0005).
            var referencedAssemblies = new Dictionary<string, ProjectId>(StringComparer.OrdinalIgnoreCase);
            foreach (var referenced in entry.Parsed!.Data.ProjectReferences ?? [])
            {
                if (_projects.TryGetValue(referenced, out var target) && target.Parsed is { } parsed)
                {
                    referencedAssemblies.TryAdd(parsed.AssemblyName, target.Id);
                }
            }

            // Asked by the file's name as it stands in the path: most references are the framework's files, 170 of
            // them in each project, and a name made for each was most of this loop in a 1,000-project solution.
            var byAssembly = referencedAssemblies.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach (var (path, properties) in entry.Parsed.References)
            {
                if ((outputs.TryGetValue(path, out var target)
                     || (referencedAssemblies.Count > 0 && byAssembly.TryGetValue(Path.GetFileNameWithoutExtension(path.AsSpan()), out target)))
                    && target != entry.Id)
                {
                    if (projects.All(p => p.ProjectId != target))
                    {
                        projects.Add(new ProjectReference(target, properties.Aliases, properties.EmbedInteropTypes));
                    }
                }
                else if (properties == MetadataReferenceProperties.Assembly)
                {
                    if (!files.TryGetValue(path, out var reference))
                    {
                        files[path] = reference = _loader.Metadata(path, properties);
                    }

                    if (reference is not null)
                    {
                        metadata.Add(reference);
                    }
                }
                else if (_loader.Metadata(path, properties) is { } aliased)
                {
                    metadata.Add(aliased); // the same instance while the file is unchanged
                }
            }

            computed[entry] = new ProjectReferences(metadata, projects);
        }

        return computed;
    }

    /// <summary>Whether the projects' references to each other close a cycle (never valid in MSBuild).</summary>
    private static bool Cyclic(Dictionary<ProjectEntry, ProjectReferences> references)
    {
        var byId = references.ToDictionary(r => r.Key.Id, r => r.Value.Projects);
        var state = new Dictionary<ProjectId, bool>(byId.Count); // false while its references are followed, true once none led back
        var path = new Stack<(ProjectId Id, int Next)>();
        foreach (var start in byId.Keys)
        {
            if (state.ContainsKey(start))
            {
                continue;
            }

            state[start] = false;
            path.Push((start, 0));
            while (path.Count > 0)
            {
                var (id, next) = path.Pop();
                var targets = byId[id];
                if (next == targets.Count)
                {
                    state[id] = true;
                    continue;
                }

                path.Push((id, next + 1));
                var target = targets[next].ProjectId;
                if (!byId.ContainsKey(target))
                {
                    continue;
                }

                if (!state.TryGetValue(target, out var done))
                {
                    state[target] = false;
                    path.Push((target, 0));
                }
                else if (!done)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Sets the references of the projects whose references aren't the ones applied last.</summary>
    private Solution ApplyReferences(Solution solution, Dictionary<ProjectEntry, ProjectReferences> references)
    {
        foreach (var (entry, (metadata, projects)) in references)
        {
            if (!metadata.SequenceEqual(entry.AppliedMetadata))
            {
                solution = solution.WithProjectMetadataReferences(entry.Id, metadata);
                entry.AppliedMetadata = metadata;
                ReferenceChanges++;
            }

            if (!projects.SequenceEqual(entry.AppliedProjects))
            {
                solution = solution.WithProjectReferences(entry.Id, projects);
                entry.AppliedProjects = projects;
                ReferenceChanges++;
            }
        }

        return solution;
    }

    private DocumentInfo SourceDocument(ProjectId project, string path, IReadOnlyList<string> folders) =>
        DocumentInfo.Create(DocumentId.CreateNewId(project, path), Path.GetFileName(path), folders, SourceCodeKind.Regular, Loader(path), path);

    private DocumentInfo FileDocument(ProjectId project, string path) =>
        DocumentInfo.Create(DocumentId.CreateNewId(project, path), Path.GetFileName(path), loader: Loader(path), filePath: path);

    private TextLoader Loader(string path) =>
        _open.TryGetValue(path, out var open)
            ? TextLoader.From(TextAndVersion.Create(open.Text, VersionStamp.Create(), path))
            : new FileTextLoader(path, defaultEncoding: null);

    /// <summary>Open documents move between their projects and Miscellaneous Files as projects come and go.</summary>
    private Solution ReconcileOpenDocuments(Solution solution)
    {
        foreach (var (path, open) in _open.ToList())
        {
            if (IsAdditionalText(path))
            {
                continue; // additional documents, loaded with the open text; never in Miscellaneous Files
            }

            var ids = ProjectDocumentIds(solution, path);
            if (ids.Length > 0 && open.MiscId is { } miscId)
            {
                solution = solution.RemoveDocument(miscId).WithDocumentText(ids, open.Text, PreservationMode.PreserveIdentity);
                _open[path] = open with { MiscId = null };
            }
            else if (ids.Length == 0 && open.MiscId is null && FitsMiscellaneous(path))
            {
                var id = DocumentId.CreateNewId(_miscId, path);
                solution = solution.AddDocument(id, Path.GetFileName(path), open.Text, filePath: path);
                _open[path] = open with { MiscId = id };
            }
        }

        return solution;
    }

    private ImmutableArray<DocumentId> ProjectDocumentIds(Solution solution, string path) =>
        [.. solution.GetDocumentIdsWithFilePath(path).Where(id => id.ProjectId != _miscId && solution.ContainsDocument(id))];

    /// <summary>
    /// Whether an open file no loaded project has goes into Miscellaneous Files, a C# project: not a Visual Basic file,
    /// which it would parse as C# (no types for the navigation bar, C# errors). Such a file is read on its own
    /// (<see cref="IsVisualBasic"/>).
    /// </summary>
    private static bool FitsMiscellaneous(string path) => !IsVisualBasic(path);

    /// <summary>A Visual Basic source file.</summary>
    public static bool IsVisualBasic(string path) => path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Razor and XAML files are additional documents: the editor's text drives their source generators (ADR 0023, 0047).</summary>
    public static bool IsAdditionalText(string path) => Razor.RazorFiles.IsRazor(path) || Xaml.XamlContext.IsXaml(path);

    /// <summary>The editor's text of an open file, or null.</summary>
    public SourceText? OpenText(string path)
    {
        lock (_gate)
        {
            return _open.TryGetValue(Path.GetFullPath(path), out var open) ? open.Text : null;
        }
    }

    /// <summary>A Razor file's additional documents (ADR 0023): its text drives the Razor source generator.</summary>
    private static Solution WithRazorText(Solution solution, string path, SourceText text, bool fromDisk = false)
    {
        foreach (var id in solution.GetDocumentIdsWithFilePath(path).Where(solution.ContainsAdditionalDocument))
        {
            solution = fromDisk
                ? solution.WithAdditionalDocumentTextLoader(id, new FileTextLoader(path, defaultEncoding: null), PreservationMode.PreserveValue)
                : solution.WithAdditionalDocumentText(id, text, PreservationMode.PreserveIdentity);
        }

        return solution;
    }

    // ------------------------------------------------------------------ open documents

    /// <summary>
    /// The encoding an open document is saved in: its file's byte order mark, else UTF-8. Emitting its debug information
    /// needs one (Hot Reload's deltas, M55: CS8055 without), and the PDB's checksums are SHA-256 of those bytes.
    /// </summary>
    private static System.Text.Encoding EncodingOf(string path)
    {
        Span<byte> bom = stackalloc byte[3];
        var read = 0;
        try
        {
            using var file = File.OpenRead(path);
            read = file.ReadAtLeast(bom, 3, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF ? new System.Text.UTF8Encoding(true)
            : read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE ? System.Text.Encoding.Unicode
            : read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF ? System.Text.Encoding.BigEndianUnicode
            : new System.Text.UTF8Encoding(false);
    }

    public void Open(string path, string text, int version)
    {
        path = Path.GetFullPath(path);
        var sourceText = SourceText.From(text, EncodingOf(path), SourceHashAlgorithm.Sha256);
        lock (_gate)
        {
            var solution = _workspace.CurrentSolution;
            if (IsAdditionalText(path))
            {
                _open[path] = new OpenDocument(version, sourceText, null);
                _workspace.Replace(WithRazorText(solution, path, sourceText));
                return;
            }

            var ids = ProjectDocumentIds(solution, path);
            DocumentId? miscId = null;
            if (ids.Length > 0)
            {
                solution = solution.WithDocumentText(ids, sourceText, PreservationMode.PreserveIdentity);
            }
            else if (FitsMiscellaneous(path))
            {
                miscId = DocumentId.CreateNewId(_miscId, path);
                solution = solution.AddDocument(miscId, Path.GetFileName(path), sourceText, filePath: path);
            }

            _open[path] = new OpenDocument(version, sourceText, miscId);
            _workspace.Replace(solution);
        }
    }

    /// <summary>Applies LSP content changes in order. Returns false when the document is not open.</summary>
    public bool Change(string path, int version, IReadOnlyList<TextDocumentContentChangeEvent> changes)
    {
        path = Path.GetFullPath(path);
        lock (_gate)
        {
            if (!_open.TryGetValue(path, out var open))
            {
                return false;
            }

            var text = open.Text;
            foreach (var change in changes)
            {
                text = change.Range is { } range
                    ? text.WithChanges(new TextChange(Positions.ToSpan(text, range), change.Text))
                    : SourceText.From(change.Text, text.Encoding, text.ChecksumAlgorithm);
            }

            var solution = _workspace.CurrentSolution;
            if (IsAdditionalText(path))
            {
                _workspace.Replace(WithRazorText(solution, path, text));
            }
            else
            {
                var ids = open.MiscId is { } miscId ? [miscId] : ProjectDocumentIds(solution, path);
                _workspace.Replace(solution.WithDocumentText(ids, text, PreservationMode.PreserveIdentity));
            }

            _open[path] = open with { Version = version, Text = text };
            return true;
        }
    }

    public void Close(string path)
    {
        path = Path.GetFullPath(path);
        lock (_gate)
        {
            if (!_open.Remove(path, out var open))
            {
                return;
            }

            var solution = _workspace.CurrentSolution;
            if (IsAdditionalText(path))
            {
                solution = WithRazorText(solution, path, open.Text, fromDisk: true);
            }
            else if (open.MiscId is { } miscId)
            {
                solution = solution.RemoveDocument(miscId);
            }
            else
            {
                // Back to the file on disk (the editor may close without saving).
                foreach (var id in ProjectDocumentIds(solution, path))
                {
                    solution = solution.WithDocumentTextLoader(id, new FileTextLoader(path, defaultEncoding: null), PreservationMode.PreserveValue);
                }
            }

            _workspace.Replace(solution);
        }
    }

    public bool IsOpen(string path)
    {
        lock (_gate)
        {
            return _open.ContainsKey(Path.GetFullPath(path));
        }
    }

    public int? Version(string path)
    {
        lock (_gate)
        {
            return _open.TryGetValue(Path.GetFullPath(path), out var open) ? open.Version : null;
        }
    }

    public IReadOnlyList<string> OpenPaths
    {
        get
        {
            lock (_gate)
            {
                return [.. _open.Keys];
            }
        }
    }

    // ------------------------------------------------------------------ lookup

    /// <summary>The document for a URI in <paramref name="solution"/>: a file (in a project or Miscellaneous Files) or a source-generated document.</summary>
    public static async ValueTask<Document?> FindDocumentAsync(Solution solution, string uri, CancellationToken cancellationToken)
    {
        if (DocumentUris.ToPath(uri) is { } path)
        {
            var ids = solution.GetDocumentIdsWithFilePath(Path.GetFullPath(path));
            return ids.IsEmpty ? null : solution.GetDocument(ids.FirstOrDefault(id => !IsMisc(solution, id)) ?? ids[0]);
        }

        if (DocumentUris.GeneratedPath(uri) is { } generatedPath)
        {
            foreach (var project in GeneratorCandidates(solution, generatedPath))
            {
                foreach (var generated in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (Paths.Comparer.Equals(generated.FilePath, generatedPath))
                    {
                        return generated;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The projects whose generators may have written <paramref name="generatedPath"/>, those under whose folder it is
    /// first (Roslyn puts a generated document's path under its project's), each group in the solution's order: asking
    /// every project in turn ran the generators of every project before the one that has it.
    /// </summary>
    private static IEnumerable<Project> GeneratorCandidates(Solution solution, string generatedPath)
    {
        static bool Under(Project project, string path) =>
            Path.GetDirectoryName(project.FilePath) is { Length: > 0 } directory
            && path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, Paths.Comparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        var projects = solution.Projects.ToList();
        return projects.Where(p => Under(p, generatedPath)).Concat(projects.Where(p => !Under(p, generatedPath)));
    }

    /// <summary>The source-generated document of a syntax tree (its virtual path identifies it).</summary>
    public static async ValueTask<Document?> FindGeneratedAsync(Solution solution, SyntaxTree tree, CancellationToken cancellationToken)
    {
        foreach (var project in GeneratorCandidates(solution, tree.FilePath))
        {
            foreach (var generated in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
            {
                if (generated.FilePath == tree.FilePath)
                {
                    return generated;
                }
            }
        }

        return null;
    }

    private static bool IsMisc(Solution solution, DocumentId id) => solution.GetProject(id.ProjectId) is { } project && IsMiscellaneous(project);

    /// <summary>Whether a project is Miscellaneous Files, the home of open files no loaded project has.</summary>
    public static bool IsMiscellaneous(Project project) => project.Name == "Miscellaneous Files";

    /// <summary>The LSP URI of a document (source-generated documents get a <c>codalus-generated</c> URI).</summary>
    public static string UriOf(Document document) =>
        document is SourceGeneratedDocument ? DocumentUris.FromGeneratedPath(document.FilePath ?? document.Name) : DocumentUris.FromPath(document.FilePath!);

    // ------------------------------------------------------------------ files changed on disk

    private void Watch(string directory)
    {
        if (_watchers.ContainsKey(directory) || _watchers.Keys.Any(w => directory.StartsWith(w + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) || !Directory.Exists(directory))
        {
            return;
        }

        // One watcher for the projects of a solution folder (M33): each watcher is an inotify instance on Linux, whose
        // default limit is 128 for all of the user's processes, and a solution of 38 projects used 38 of them.
        if (_watchers.Keys.Select(w => SolutionFolderAbove(w, directory)).FirstOrDefault(s => s is not null) is { } solutionFolder)
        {
            foreach (var covered in _watchers.Keys.Where(w => Paths.Comparer.Equals(w, solutionFolder) || w.StartsWith(solutionFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _watchers[covered].Dispose();
                _watchers.Remove(covered);
            }

            directory = solutionFolder;
        }

        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        watcher.Changed += (_, e) => OnFileChanged(e.FullPath);
        watcher.Created += (_, e) => OnFileChanged(e.FullPath);
        watcher.Renamed += (_, e) => OnFileChanged(e.FullPath);
        watcher.EnableRaisingEvents = true;
        _watchers[directory] = watcher;

        // The folders of .editorconfig files this watcher covers now need no watcher of their own.
        foreach (var covered in _configWatchers.Keys.Where(c => IsUnder(c, directory)).ToList())
        {
            _configWatchers[covered].Watcher.Dispose();
            _configWatchers.Remove(covered);
        }
    }

    /// <summary>
    /// The analyzer config files above a project's folder (an <c>.editorconfig</c> next to the solution file, a
    /// <c>.globalconfig</c> at the repository's root), which no project folder's watcher covers when the solution has
    /// one project, or its projects have no solution folder in common: their folders, without the folders below them,
    /// for those files only. The SDK's and packages' config files are in no folder above a project's.
    /// </summary>
    private void WatchConfigsAbove(string projectDirectory, IReadOnlyList<string> configFiles)
    {
        foreach (var file in configFiles)
        {
            if (Path.GetDirectoryName(file) is not { } directory || !IsUnder(projectDirectory, directory) || Paths.Comparer.Equals(projectDirectory, directory)
                || _watchers.Keys.Any(w => IsUnder(directory, w)) || !Directory.Exists(directory))
            {
                continue;
            }

            if (!_configWatchers.TryGetValue(directory, out var entry))
            {
                var names = new HashSet<string>(Paths.Comparer);
                var watcher = new FileSystemWatcher(directory)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                void Changed(string path)
                {
                    bool watched;
                    lock (names)
                    {
                        watched = names.Contains(Path.GetFileName(path));
                    }

                    if (watched)
                    {
                        OnFileChanged(path);
                    }
                }

                watcher.Changed += (_, e) => Changed(e.FullPath);
                watcher.Created += (_, e) => Changed(e.FullPath);
                watcher.Renamed += (_, e) => Changed(e.FullPath);
                watcher.EnableRaisingEvents = true;
                entry = (watcher, names);
                _configWatchers[directory] = entry;
            }

            lock (entry.Names)
            {
                entry.Names.Add(Path.GetFileName(file));
            }
        }
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or a path below it.</summary>
    private static bool IsUnder(string path, string folder) =>
        Paths.Comparer.Equals(path, folder) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The folder of the solution that holds both <paramref name="a"/> and <paramref name="b"/>: their common ancestor,
    /// or the folder above it, when it has a solution file (never a root or the home folder). Null otherwise (separate
    /// watchers).
    /// </summary>
    internal static string? SolutionFolderAbove(string a, string b)
    {
        var home = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var common = CommonAncestor(a, b);
        for (var level = 0; common is not null && level <= 1; level++, common = Path.GetDirectoryName(common))
        {
            if ((Path.GetPathRoot(common) is { } root && Paths.Comparer.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(common)))
                || Paths.Comparer.Equals(home, Path.TrimEndingDirectorySeparator(common)))
            {
                return null;
            }

            try
            {
                if (Directory.EnumerateFiles(common, "*.sln*").Any(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)))
                {
                    return common;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    private static string? CommonAncestor(string a, string b)
    {
        for (var candidate = a; candidate is not null; candidate = Path.GetDirectoryName(candidate))
        {
            if (Paths.Comparer.Equals(candidate, b) || b.StartsWith(Path.TrimEndingDirectorySeparator(candidate) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
    }

    private void OnFileChanged(string path)
    {
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(path) is { } folder && _analyzerFolders.ContainsKey(folder))
        {
            _analyzerTimer.Change(1000, Timeout.Infinite);
        }

        lock (_changedFiles)
        {
            _changedFiles.Add(path);
        }

        _reloadTimer.Change(200, Timeout.Infinite);
    }

    private void ReloadChangedFiles()
    {
        string[] changed;
        lock (_changedFiles)
        {
            changed = [.. _changedFiles];
            _changedFiles.Clear();
        }

        var reloaded = new List<string>();
        lock (_gate)
        {
            var solution = _workspace.CurrentSolution;
            foreach (var path in changed.Where(p => !_open.ContainsKey(p)))
            {
                var ids = solution.GetDocumentIdsWithFilePath(path);
                if (ids.IsEmpty)
                {
                    continue;
                }

                var loader = new FileTextLoader(path, defaultEncoding: null);
                foreach (var id in ids)
                {
                    solution = solution.ContainsDocument(id) ? solution.WithDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                        : solution.ContainsAdditionalDocument(id) ? solution.WithAdditionalDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                        : solution.ContainsAnalyzerConfigDocument(id) ? solution.WithAnalyzerConfigDocumentTextLoader(id, loader, PreservationMode.PreserveValue)
                        : solution;
                }

                reloaded.Add(path);
            }

            _workspace.Replace(solution);
            if (reloaded.Count > 0)
            {
                Interlocked.Increment(ref _generation);
            }
        }

        if (reloaded.Count > 0)
        {
            FilesReloaded?.Invoke(this, reloaded);
        }
    }

    public void Dispose()
    {
        _reloadTimer.Dispose();
        _analyzerTimer.Dispose();
        lock (_gate)
        {
            foreach (var watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
            foreach (var (watcher, _) in _configWatchers.Values)
            {
                watcher.Dispose();
            }

            _configWatchers.Clear();
        }

        _workspace.Dispose();
    }
}
