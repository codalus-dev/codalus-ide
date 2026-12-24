using System.Reflection;
using System.Text.Json;
using Codalus.Projects.Host;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>The kept evaluations (ADR 0147) on their own: what an entry holds, and when it stands.</summary>
public sealed class EvaluationCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-evalcache-" + Guid.NewGuid().ToString("N"));

    public EvaluationCacheTests() => Directory.CreateDirectory(Path.Combine(_root, "src", "App", "obj"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Project => Path.Combine(_root, "src", "App", "App.csproj");

    private string Props => Path.Combine(_root, "Directory.Build.props");

    private string Assets => Path.Combine(_root, "src", "App", "obj", "project.assets.json");

    private string Cache => EvaluationCache.Directory(Path.Combine(_root, ".codalus", "state", "App.slnx"), "Debug|Any CPU");

    private static FileStamp Stamp(string file) => new(file, EvaluationCache.StampOf(new FileInfo(file)));

    private EvaluationCacheEntry Evaluated()
    {
        File.WriteAllText(Project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Props, "<Project />");
        File.WriteAllText(Assets, "{}");
        var info = new ProjectInfo(
            Project,
            "App",
            ProjectStates.Loaded,
            null,
            ["net10.0"],
            "Exe",
            [new ProjectItemInfo("Compile", Path.Combine(_root, "src", "App", "Program.cs"), null, null)],
            [new ReferenceInfo(ReferenceKinds.Package, "Contoso.Text", "1.2.3", null, "net10.0", true)],
            ["A note from the assets file."],
            true)
        {
            IsAspireHost = true,
            CoreClrFrameworks = ["net10.0"],
        };
        return new EvaluationCacheEntry(EvaluationCache.Schema, "host", "Debug", "AnyCPU", info, [Props], Assets, File.GetLastWriteTimeUtc(Assets), "F1",
            Path.Combine(_root, "src", "App", "obj"), null, PerFramework: true, [Stamp(Project), Stamp(Props), Stamp(Assets)]);
    }

    private EvaluationCacheEntry? Read(out string? miss, string identity = "host", string configuration = "Debug", string platform = "AnyCPU") =>
        EvaluationCache.TryRead(Cache, identity, Project, configuration, platform, new StampMemo(), out miss);

    private static string Json(ProjectInfo info) => JsonSerializer.Serialize(info, ProjectJsonContext.Default.ProjectInfo);

    [Fact]
    public void An_entry_is_read_back_as_the_project_was_evaluated()
    {
        var evaluated = Evaluated();
        Directory.CreateDirectory(Cache);
        Assert.True(EvaluationCache.Write(Cache, evaluated));

        var kept = Read(out var miss);
        Assert.Null(miss);
        Assert.NotNull(kept);

        // What the shell is sent is the same text (the build host sends a project again only when it differs).
        Assert.Equal(Json(evaluated.Info!), Json(kept.Info!));
        Assert.Equal(evaluated.Imports, kept.Imports);
        Assert.Equal(evaluated.AssetsFile, kept.AssetsFile);
        Assert.Equal(evaluated.AssetsStamp, kept.AssetsStamp);
        Assert.Equal(DateTimeKind.Utc, kept.AssetsStamp.Kind);
        Assert.Equal("F1", kept.Fingerprint);
        Assert.Equal(evaluated.IntermediateDirectory, kept.IntermediateDirectory);
        Assert.True(kept.PerFramework);
        Assert.Equal(evaluated.Stamps, kept.Stamps);
        Assert.Null(kept.NetFrameworkRestore);
    }

    [Fact]
    public void An_entry_stands_only_for_its_host_its_configuration_and_unchanged_files()
    {
        var evaluated = Evaluated();
        Directory.CreateDirectory(Cache);
        Assert.True(EvaluationCache.Write(Cache, evaluated));
        Assert.NotNull(Read(out _));

        // Another build of the host, or another SDK: the project model or the evaluation may differ.
        Assert.Null(Read(out var miss, identity: "another host"));
        Assert.Equal("another version or SDK", miss);

        // The solution maps the project to another configuration now.
        Assert.Null(Read(out miss, configuration: "Release"));
        Assert.Equal("another configuration", miss);
        Assert.Null(Read(out miss, platform: "x64"));
        Assert.Equal("another configuration", miss);

        // An import edited: another size, or only another date.
        File.WriteAllText(Props, "<Project><PropertyGroup /></Project>");
        Assert.Null(Read(out miss));
        Assert.Equal("changed: " + Props, miss);
        File.WriteAllText(Props, "<Project />");
        File.SetLastWriteTimeUtc(Props, DateTime.UtcNow.AddMinutes(-7));
        Assert.Null(Read(out miss));
        Assert.Equal("changed: " + Props, miss);

        // Kept again as it is now, it stands; without its assets file (obj deleted), it doesn't.
        Assert.True(EvaluationCache.Write(Cache, evaluated with { Stamps = [Stamp(Project), Stamp(Props), Stamp(Assets)] }));
        Assert.NotNull(Read(out _));
        File.Delete(Assets);
        Assert.Null(Read(out miss));
        Assert.Equal("changed: " + Assets, miss);
    }

    [Fact]
    public void A_file_missing_when_the_project_was_evaluated_must_still_be_missing()
    {
        var evaluated = Evaluated();
        var missing = Path.Combine(_root, "src", "App", "packages.config");
        Directory.CreateDirectory(Cache);
        Assert.True(EvaluationCache.Write(Cache, evaluated with { Stamps = [.. evaluated.Stamps!, Stamp(missing)] }));
        Assert.NotNull(Read(out _));

        File.WriteAllText(missing, "<packages />");
        Assert.Null(Read(out var miss));
        Assert.Equal("changed: " + missing, miss);
    }

    [Fact]
    public void A_non_sdk_project_keeps_what_it_restores_and_an_entry_can_be_deleted()
    {
        var restore = new NetFrameworkRestore([new NetFramework.PackagesConfigEntry("Contoso.Legacy", "2.0.0", "net48", false)], Path.Combine(_root, "packages"), "net48", null);
        Directory.CreateDirectory(Cache);
        Assert.True(EvaluationCache.Write(Cache, Evaluated() with { NetFrameworkRestore = restore }));
        var kept = Read(out _)?.NetFrameworkRestore;
        Assert.NotNull(kept);
        Assert.Equal(restore.Packages, kept.Packages);
        Assert.Equal(restore.RepositoryPath, kept.RepositoryPath);
        Assert.Equal("net48", kept.ReferenceAssemblies);

        // What it lacks is asked of the disk when it is needed, never read from the file.
        Assert.DoesNotContain("IsComplete", File.ReadAllText(EvaluationCache.FileOf(Cache, Project)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MissingPackages", File.ReadAllText(EvaluationCache.FileOf(Cache, Project)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MissingReferenceAssemblies", File.ReadAllText(EvaluationCache.FileOf(Cache, Project)), StringComparison.OrdinalIgnoreCase);

        // A project that no longer loads: its entry goes, so the next session evaluates it. Twice is fine.
        Assert.True(EvaluationCache.Delete(Cache, Project));
        Assert.True(EvaluationCache.Delete(Cache, Project));
        Assert.Null(Read(out var miss));
        Assert.Equal("no entry", miss);
    }

    [Fact]
    public void A_corrupt_or_foreign_entry_is_a_miss_and_entries_of_projects_that_left_are_pruned()
    {
        var evaluated = Evaluated();
        Directory.CreateDirectory(Cache);
        File.WriteAllText(EvaluationCache.FileOf(Cache, Project), "{ not json");
        Assert.Null(Read(out var miss));
        Assert.Equal("unreadable", miss);

        File.WriteAllText(EvaluationCache.FileOf(Cache, Project), "{}");
        Assert.Null(Read(out miss));
        Assert.Equal("another version or SDK", miss);

        // An entry copied under another project's name isn't that project's.
        var other = Path.Combine(_root, "src", "Other", "Other.csproj");
        Assert.True(EvaluationCache.Write(Cache, evaluated));
        File.Copy(EvaluationCache.FileOf(Cache, Project), EvaluationCache.FileOf(Cache, other));
        Assert.Null(EvaluationCache.TryRead(Cache, "host", other, "Debug", "AnyCPU", new StampMemo(), out miss));
        Assert.Equal("unreadable", miss);

        File.WriteAllText(Path.Combine(Cache, "App-0000.json.123.tmp"), "half a write");
        EvaluationCache.Prune(Cache, [Project]);
        Assert.Equal([EvaluationCache.FileOf(Cache, Project)], Directory.GetFiles(Cache));
    }

    [Fact]
    public void Each_solution_configuration_and_each_project_path_has_its_own_place()
    {
        var state = Path.Combine(_root, ".codalus", "state", "App.slnx");
        var debug = EvaluationCache.Directory(state, "Debug|Any CPU");
        Assert.StartsWith(Path.Combine(state, "evaluation", "Debug_Any CPU-"), debug, StringComparison.Ordinal);
        Assert.NotEqual(debug, EvaluationCache.Directory(state, "Release|Any CPU"));
        Assert.NotEqual(debug, EvaluationCache.Directory(state, "Debug_Any CPU")); // the same letters once the bar is replaced
        Assert.Equal(-1, Path.GetFileName(debug).IndexOfAny(Path.GetInvalidFileNameChars()));

        // Two projects of one name, in two folders.
        var a = EvaluationCache.FileOf(debug, Path.Combine(_root, "a", "Lib.csproj"));
        Assert.StartsWith("Lib-", Path.GetFileName(a), StringComparison.Ordinal);
        Assert.NotEqual(a, EvaluationCache.FileOf(debug, Path.Combine(_root, "b", "Lib.csproj")));
    }
}

/// <summary>
/// A solution opened again (ADR 0147): the real build host on a copy of samples/ProjectSystem shows the projects as it
/// evaluated them in the session before, then evaluates them and corrects what changed meanwhile.
/// </summary>
public sealed class EvaluationCacheIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(4);
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-evaluations-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    /// <summary>What the host sent, in order: <c>project Name</c>, <c>loaded</c>, <c>checking</c>, <c>checked</c>, <c>inputs Name</c>.</summary>
    private readonly List<string> _events = [];
    private SolutionService _service = null!;

    private string Fixture => Path.Combine(_root, "ProjectSystem");

    private string Slnx => Path.Combine(Fixture, "ProjectSystem.slnx");

    private string AppProject => Path.Combine(Fixture, "src", "App", "App.csproj");

    private string CoreProject => Path.Combine(Fixture, "src", "Core", "Core.csproj");

    private string TestsProject => Path.Combine(Fixture, "tests", "Core.Tests", "Core.Tests.csproj");

    private string CacheFolder => Path.Combine(SolutionStateLayout.Directory(Slnx, isFolder: false), EvaluationCache.FolderName);

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(s_timeout).Token).Token;

    public ValueTask InitializeAsync()
    {
        var host = BuildHostIntegrationTests.HostAssemblyPath;
        Assert.True(File.Exists(host), $"Build host not built: {host}");
        Copy(Path.Combine(BuildHostIntegrationTests.RepoRoot, "samples", "ProjectSystem"), Fixture);

        // The fixture inherits nothing from the repository, as in samples/.
        File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), "<Project />");
        Codalus.Tests.FixtureSdk.Pin(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>");
        _service = new SolutionService(() => host, new SupervisionPolicy { InitialBackoff = TimeSpan.FromMilliseconds(50) });
        _service.Log += (_, line) =>
        {
            Console.Error.WriteLine("[host] " + line);
            lock (_log)
            {
                _log.Add(line);
            }
        };
        _service.ProjectChanged += (_, project) => Record("project " + project.Name);
        _service.ProgressChanged += (_, progress) =>
        {
            if (progress.Completed)
            {
                Record("loaded");
            }
        };
        _service.CheckProgressChanged += (_, progress) => Record(progress.Completed ? "checked" : "checking");
        _service.CompilerInputsChanged += (_, inputs) => Record("inputs " + Path.GetFileNameWithoutExtension(inputs.Path));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Record(string what)
    {
        lock (_events)
        {
            if (what != "checking" || _events.LastOrDefault() != "checking")
            {
                _events.Add(what);
            }
        }
    }

    private List<string> Events()
    {
        lock (_events)
        {
            return [.. _events];
        }
    }

    private string Log()
    {
        lock (_log)
        {
            return string.Join(Environment.NewLine, _log);
        }
    }

    private bool Logged(string text)
    {
        lock (_log)
        {
            return _log.Any(l => l.Contains(text, StringComparison.Ordinal));
        }
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source).Where(d => Path.GetFileName(d) is not ("bin" or "obj")))
        {
            Copy(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    private async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(started.Elapsed < s_timeout, $"Timed out waiting for {what}.{Environment.NewLine}Events: {string.Join(", ", Events())}{Environment.NewLine}{Log()}");
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }

    private bool Ok(string path) => _service.CompilerInputs.TryGetValue(path, out var inputs) && inputs.State == CompilerInputStates.Ok;

    private bool HasInputs => Ok(AppProject) && Ok(CoreProject) && Ok(TestsProject) && _service.DesignTimeProgress is { Completed: true };

    /// <summary>
    /// The compiler inputs of <paramref name="configuration"/>. After a switch, the service still has the configuration
    /// before's, and its design-time builds as done, until the new ones start: <see cref="HasInputs"/> alone took those
    /// for the new ones (a contributor's Mac, PR #928).
    /// </summary>
    private bool HasInputsOf(string configuration) =>
        HasInputs && new[] { AppProject, CoreProject, TestsProject }.All(p => _service.CompilerInputs[p].Arguments.Any(a => a.Contains(configuration, StringComparison.Ordinal)));

    /// <summary>Opens the solution in a new session, as after a restart, and returns once nothing more is to come.</summary>
    private async Task OpenAsync(bool restore = false)
    {
        lock (_log)
        {
            _log.Clear();
        }

        lock (_events)
        {
            _events.Clear();
        }

        await _service.OpenAsync(Slnx, trusted: true, restore, Timeout());
        await WaitUntilAsync(() => _service.Progress is { Completed: true } && _service.CheckProgress is null or { Completed: true } && Logged("Evaluated 3 project(s)"), "the projects");
        if (restore)
        {
            await WaitUntilAsync(() => _service.RestoreState is "succeeded", "the restore");
        }

        await WaitUntilAsync(() => HasInputs, "the compiler inputs");

        // Then quiet: what the restore's files set off (the watcher's evaluations, their design-time builds) is done too.
        var seen = -1;
        await WaitUntilAsync(() =>
        {
            Thread.Sleep(restore ? 3000 : 1000);
            lock (_log)
            {
                var settled = _log.Count == seen && HasInputs && _service.Progress is { Completed: true };
                seen = _log.Count;
                return settled;
            }
        }, "the host to settle");
    }

    private async Task OpenFirstAsync()
    {
        await OpenAsync(restore: true);
        Assert.DoesNotContain("as evaluated in the last session", Log(), StringComparison.Ordinal);
        Assert.Null(_service.CheckProgress);
        Assert.Equal(3, Directory.GetFiles(CacheFolder, "*.json", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task A_solution_opened_again_shows_its_projects_as_evaluated_last_and_then_checks_them()
    {
        await OpenFirstAsync();
        var first = _service.Projects.ToDictionary(p => p.Key, p => JsonSerializer.Serialize(p.Value, ProjectJsonContext.Default.ProjectInfo));
        var firstInputs = _service.CompilerInputs[AppProject].Arguments;

        await OpenAsync();
        var log = Log();
        var events = Events();
        Assert.Contains("Showing 3 of 3 project(s) as evaluated in the last session", log, StringComparison.Ordinal);
        Assert.Contains("Checked 3 project(s): each is as it was shown.", log, StringComparison.Ordinal);

        // Every project came once, before anything was evaluated, and the solution was loaded then; the check sent none again.
        var loaded = events.IndexOf("loaded");
        var checking = events.IndexOf("checking");
        Assert.True(loaded == 3 && checking > loaded, string.Join(", ", events));
        Assert.Equal(["project App", "project Core", "project Core.Tests"], events.Take(3).Order(StringComparer.Ordinal));
        Assert.Equal(3, events.Count(e => e.StartsWith("project ", StringComparison.Ordinal)));
        Assert.Contains("checked", events);
        Assert.Equal(first, _service.Projects.ToDictionary(p => p.Key, p => JsonSerializer.Serialize(p.Value, ProjectJsonContext.Default.ProjectInfo)));

        // Their compiler inputs came from the design-time build cache, once, and nothing was built.
        Assert.Contains("Design-time build of 0 project(s)", log, StringComparison.Ordinal);
        Assert.Contains("3 unchanged project(s) from the cache", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Design-time build of 1 project(s)", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Design-time build of 3 project(s)", log, StringComparison.Ordinal);
        Assert.Equal(3, events.Count(e => e.StartsWith("inputs ", StringComparison.Ordinal)));
        Assert.Equal(firstInputs, _service.CompilerInputs[AppProject].Arguments);
        Assert.Equal(3, _service.DesignTimeProgress?.CacheHits);

        // The packages are checked against the projects as evaluated now: restored a moment ago, they aren't again.
        await OpenAsync(restore: true);
        Assert.Contains("Showing 3 of 3 project(s)", Log(), StringComparison.Ordinal);
        Assert.Contains("Packages of 3 project(s) are up to date", Log(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_changed_outside_the_ide_is_corrected_by_the_check()
    {
        await OpenFirstAsync();
        await _service.CloseAsync();

        // Source files come and go with the folder (globs): no file the evaluation read says so.
        var added = Path.Combine(Fixture, "src", "Core", "AddedOutside.cs");
        File.WriteAllText(added, "namespace Core; public static class AddedOutside { }");

        await OpenAsync();
        var log = Log();
        var events = Events();
        Assert.Contains("Showing 3 of 3 project(s) as evaluated in the last session", log, StringComparison.Ordinal);
        Assert.Contains("Checked 3 project(s): 1 changed since the last session (Core.csproj).", log, StringComparison.Ordinal);

        // Core came twice: as it was, and as it is. The others once.
        Assert.Equal(2, events.Count(e => e == "project Core"));
        Assert.Equal(1, events.Count(e => e == "project App"));
        Assert.True(events.LastIndexOf("project Core") > events.IndexOf("checking"), string.Join(", ", events));
        Assert.Contains(_service.Projects[CoreProject].Items, i => i.Path == added);

        // Its compiler inputs, and those of the projects that reference it, were built again with the file.
        Assert.Contains(_service.CompilerInputs[CoreProject].Arguments, a => a.EndsWith("AddedOutside.cs", StringComparison.Ordinal));
        Assert.Contains("Core.csproj: inputs changed", log, StringComparison.Ordinal);
        Assert.True(events.Count(e => e == "inputs App") >= 2, string.Join(", ", events));

        // The next session shows it as it is now.
        await OpenAsync();
        Assert.Contains("Checked 3 project(s): each is as it was shown.", Log(), StringComparison.Ordinal);
        Assert.Equal(1, Events().Count(e => e == "project Core"));
        Assert.Contains(_service.Projects[CoreProject].Items, i => i.Path == added);

        // A file deleted outside goes the same way.
        await _service.CloseAsync();
        File.Delete(added);
        await OpenAsync();
        Assert.Contains("1 changed since the last session (Core.csproj)", Log(), StringComparison.Ordinal);
        Assert.DoesNotContain(_service.Projects[CoreProject].Items, i => i.Path == added);
        Assert.DoesNotContain(_service.CompilerInputs[CoreProject].Arguments, a => a.EndsWith("AddedOutside.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_whose_file_changed_is_evaluated_before_it_is_shown()
    {
        await OpenFirstAsync();
        await _service.CloseAsync();

        var xml = File.ReadAllText(AppProject);
        File.WriteAllText(AppProject, xml.Replace("<OutputType>Exe</OutputType>", "<OutputType>WinExe</OutputType>", StringComparison.Ordinal));
        Assert.NotEqual(xml, File.ReadAllText(AppProject));

        await OpenAsync();
        var log = Log();
        var events = Events();
        Assert.Contains("Showing 2 of 3 project(s) as evaluated in the last session", log, StringComparison.Ordinal);
        Assert.Contains("App.csproj: changed: " + AppProject, log, StringComparison.Ordinal);

        // The solution loads as one with nothing kept: by evaluating, with no check; App is never shown as it was.
        Assert.Null(_service.CheckProgress);
        Assert.DoesNotContain("checking", events);
        Assert.Equal(1, events.Count(e => e == "project App"));
        Assert.True(events.IndexOf("project App") < events.IndexOf("loaded"), string.Join(", ", events));
        Assert.Equal("WinExe", _service.Projects[AppProject].OutputType);

        // And is kept as it is now.
        await OpenAsync();
        Assert.Contains("Showing 3 of 3 project(s)", Log(), StringComparison.Ordinal);
        Assert.Equal("WinExe", _service.Projects[AppProject].OutputType);
    }

    /// <summary>
    /// A solution closed between its restore and the evaluation that follows it keeps evaluations from before the
    /// restore. The next session shows none of them, loads by evaluating, and says why: it said nothing, so a shell test
    /// that opened the solution again in that moment waited four minutes for a check that never started, with nothing
    /// in the log to explain it (Linux CI, run 51372673268).
    /// </summary>
    [Fact]
    public async Task Projects_restored_after_they_were_kept_are_evaluated_and_the_log_says_why()
    {
        await OpenFirstAsync();
        await _service.CloseAsync();

        // As a restore's last write: each assets file is newer than the one its project's kept evaluation knows.
        string[] projects = [AppProject, CoreProject, TestsProject];
        foreach (var project in projects)
        {
            var assets = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
            Assert.True(File.Exists(assets), assets);
            File.SetLastWriteTimeUtc(assets, File.GetLastWriteTimeUtc(assets).AddSeconds(5));
        }

        await OpenAsync();
        var log = Log();
        Assert.Contains("Showing 0 of 3 project(s) as evaluated in the last session", log, StringComparison.Ordinal);
        Assert.Contains("App.csproj: changed: " + Path.Combine(Path.GetDirectoryName(AppProject)!, "obj", "project.assets.json"), log, StringComparison.Ordinal);
        Assert.Null(_service.CheckProgress);
        Assert.Equal(3, _service.Projects.Count);

        // And they are kept as they are now.
        await OpenAsync();
        Assert.Contains("Showing 3 of 3 project(s)", Log(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A switch back while the evaluations of the configuration switched to are being kept: they were written into its
    /// folder as the other configuration's, so it had none on the next switch (Linux CI, run 51547941206).
    /// </summary>
    [Fact]
    public async Task Evaluations_are_kept_for_the_configuration_they_were_evaluated_with()
    {
        await OpenFirstAsync();
        lock (_log)
        {
            _log.Clear();
        }

        await _service.SetConfigurationAsync(new SolutionConfigurationInfo("Release", "Any CPU"), Timeout());
        await WaitUntilAsync(() => Logged("Evaluated 3 project(s)"), "the evaluation for Release");
        await _service.SetConfigurationAsync(new SolutionConfigurationInfo("Debug", "Any CPU"), Timeout());
        await WaitUntilAsync(() => Logged("Checked 3 project(s)"), "the check of Debug");

        lock (_log)
        {
            _log.Clear();
        }

        await _service.SetConfigurationAsync(new SolutionConfigurationInfo("Release", "Any CPU"), Timeout());
        await WaitUntilAsync(() => Logged("as evaluated in the last session"), "Release shown again");
        Assert.Contains("Showing 3 of 3 project(s)", Log(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_configuration_has_its_own_evaluations()
    {
        await OpenFirstAsync();

        // Switched to for the first time: evaluated, and kept.
        lock (_log)
        {
            _log.Clear();
        }

        await _service.SetConfigurationAsync(new SolutionConfigurationInfo("Release", "Any CPU"), Timeout());
        await WaitUntilAsync(() => Logged("Evaluated 3 project(s)") && Logged("(Release|Any CPU)") && HasInputsOf("Release"), "Release");
        Assert.DoesNotContain("as evaluated in the last session", Log(), StringComparison.Ordinal);
        Assert.Equal(2, Directory.GetDirectories(CacheFolder).Length);

        // Back to Debug, and to Release again: both are shown from what was kept, then checked.
        foreach (var configuration in new[] { "Debug", "Release" })
        {
            lock (_log)
            {
                _log.Clear();
            }

            await _service.SetConfigurationAsync(new SolutionConfigurationInfo(configuration, "Any CPU"), Timeout());
            await WaitUntilAsync(() => Logged("Checked 3 project(s)") && HasInputsOf(configuration), configuration);
            Assert.Contains($"Showing 3 of 3 project(s) as evaluated in the last session, in", Log(), StringComparison.Ordinal);
            Assert.Contains($"({configuration}|Any CPU); checking them now.", Log(), StringComparison.Ordinal);
        }
    }
}
