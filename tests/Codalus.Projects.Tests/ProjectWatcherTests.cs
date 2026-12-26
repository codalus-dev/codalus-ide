using Codalus.Projects.Host;

namespace Codalus.Projects.Tests;

/// <summary>
/// The build host's file watcher keeps NuGet's restore outputs back while the IDE's own restore runs: a restore that
/// wrote them project by project (minutes of it with a package source unreachable off a VPN) evaluated and built each
/// one again as it came, restarting the C# analysis every time.
/// </summary>
public sealed class ProjectWatcherTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-watcher-" + Guid.NewGuid().ToString("N"));
    private readonly List<ProjectWatcher.Changes> _reported = [];
    private readonly ProjectWatcher _watcher;
    private readonly string _project;

    public ProjectWatcherTests()
    {
        _project = Path.Combine(_root, "App", "App.csproj");
        Directory.CreateDirectory(Path.Combine(_root, "App", "obj"));
        File.WriteAllText(_project, "<Project />");
        _watcher = new ProjectWatcher(changes =>
        {
            lock (_reported)
            {
                _reported.Add(changes);
            }

            return Task.CompletedTask;
        });
    }

    public async ValueTask InitializeAsync()
    {
        _watcher.Watch(_root, null, [_project]);

        // FSEvents can still deliver the fixture's own writes from just before the watch started: they were reported
        // while the test held the restore outputs (macOS CI, jobs 121931344903 and 122003721208). Events come in
        // order, so once a folder created now is reported those have been too, and the tests start from there. (A
        // folder, as its creation is one event; a file's write can come as a second one, after the clear.)
        Directory.CreateDirectory(Path.Combine(_root, "App", "Fence"));
        await WaitUntilAsync(() => Reported().Any(c => c.Directories.Contains(Path.Combine(_root, "App"))));
        lock (_reported)
        {
            _reported.Clear();
        }
    }

    private string Obj(string name) => Path.Combine(_root, "App", "obj", name);

    private void WriteRestoreOutputs()
    {
        File.WriteAllText(Obj("project.assets.json"), "{}");
        File.WriteAllText(Obj("App.csproj.nuget.g.props"), "<Project />");
        File.WriteAllText(Obj("App.csproj.nuget.g.targets"), "<Project />");
    }

    private List<ProjectWatcher.Changes> Reported()
    {
        lock (_reported)
        {
            return [.. _reported];
        }
    }

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(30), "Timed out.");
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Their tests are read by the IDE itself (ADR 0153), so it hears of a write, which changes no folder's files; a generated file's and C#'s aren't reported.</summary>
    [Fact]
    public async Task A_written_fsharp_file_is_reported_as_a_source_file()
    {
        var source = Path.Combine(_root, "App", "Tests.fs");
        File.WriteAllText(source, "module Tests");
        await WaitUntilAsync(() => Reported().Any(c => c.SourceFiles.Contains(source)));
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken); // the creation's own events
        lock (_reported)
        {
            _reported.Clear();
        }

        File.WriteAllText(Obj("App.AssemblyInfo.fs"), "module Generated");
        File.WriteAllText(source, "module Tests\nlet x = 1");
        await WaitUntilAsync(() => Reported().Any(c => c.SourceFiles.Contains(source)));
        Assert.All(Reported(), c => Assert.DoesNotContain(Obj("App.AssemblyInfo.fs"), c.SourceFiles));
    }

    [Fact]
    public async Task Restore_outputs_wait_for_the_restore_and_go_to_it()
    {
        _watcher.HoldRestoreOutputs();
        WriteRestoreOutputs();
        await Task.Delay(1500, TestContext.Current.CancellationToken); // well past the watcher's 300 ms debounce
        Assert.Empty(Reported());

        var held = _watcher.TakeRestoreOutputs();
        Assert.Equal(["App.csproj.nuget.g.props", "App.csproj.nuget.g.targets"], held.MSBuildFiles.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("App", Path.GetFileName(Assert.Single(held.Directories))); // the project folder of the assets file
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Empty(Reported()); // the restore evaluates them, not the watcher

        // With no restore running, they are reported as they come.
        File.WriteAllText(Obj("project.assets.json"), "{ }");
        await WaitUntilAsync(() => Reported().Any(c => c.Directories.Any(d => Path.GetFileName(d) == "App")));
    }

    [Fact]
    public async Task A_restore_that_fails_hands_what_it_wrote_back_to_the_watcher()
    {
        _watcher.HoldRestoreOutputs();
        WriteRestoreOutputs();
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Empty(Reported());

        _watcher.ResumeRestoreOutputs();
        await WaitUntilAsync(() => Reported().Any(c => c.MSBuildFiles.Any(f => Path.GetFileName(f) == "App.csproj.nuget.g.props")));
        Assert.Contains(Reported(), c => c.Directories.Any(d => Path.GetFileName(d) == "App"));
    }

    [Fact]
    public async Task Dropped_events_report_the_watched_folders_and_say_anything_below_may_have_changed()
    {
        // Show All Files lists the projects whose folders hold a changed folder: the watched folders alone held no nested
        // project, and every listing stayed as it was, deleted files and all (M56).
        _watcher.OnOverflow();
        await WaitUntilAsync(() => Reported().Any(c => c.Overflowed));
        var overflow = Reported().First(c => c.Overflowed);
        Assert.True(overflow.SolutionFileChanged);
        Assert.Contains(_root, overflow.Directories);

        // What comes after doesn't say so.
        Directory.CreateDirectory(Path.Combine(_root, "App", "Models"));
        await WaitUntilAsync(() => Reported().Any(c => !c.Overflowed && c.Directories.Contains(Path.Combine(_root, "App"))));
        Assert.Single(Reported(), c => c.Overflowed);
    }

    /// <summary>
    /// An <c>.editorconfig</c> added or deleted above the projects' folders changes what each one below compiles with: the
    /// language service kept a deleted one's rules, and knew nothing of a new one, until the project was evaluated again.
    /// One written over in place, or by an editor's atomic save (renamed onto it), is a change to its text, which the
    /// language service reads itself: not a reason to evaluate every project below the solution's folder again.
    /// </summary>
    [Fact]
    public async Task An_editorconfig_added_or_deleted_is_reported_with_its_folder()
    {
        var editorConfig = Path.Combine(_root, ".editorconfig");
        await File.WriteAllTextAsync(editorConfig, "root = true\n", TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Reported().Any(c => c.ConfigFolders.Contains(_root)));

        lock (_reported)
        {
            _reported.Clear();
        }

        // Written over, in place and by a rename onto it; then a fence, so everything before it has been reported.
        await File.WriteAllTextAsync(editorConfig, "root = true\n[*.cs]\n", TestContext.Current.CancellationToken);
        var temporary = Path.Combine(_root, ".editorconfig.tmp");
        await File.WriteAllTextAsync(temporary, "root = true\n[*]\n", TestContext.Current.CancellationToken);
        File.Move(temporary, editorConfig, overwrite: true);
        Directory.CreateDirectory(Path.Combine(_root, "App", "Fence2"));
        await WaitUntilAsync(() => Reported().Any(c => c.Directories.Contains(Path.Combine(_root, "App"))));
        Assert.All(Reported(), c => Assert.Empty(c.ConfigFolders));

        File.Delete(editorConfig);
        await WaitUntilAsync(() => Reported().Any(c => c.ConfigFolders.Contains(_root)));
    }

    /// <summary>
    /// The events an <c>.editorconfig</c> written over or replaced raises elsewhere, raised on any OS: Windows reports a
    /// file renamed onto one (an editor's atomic save, <c>File.Move</c> with overwrite) as that one deleted, then the rename
    /// (nightly 50696418829); macOS reports one written over soon after it was made as created again (FSEvents merges the
    /// flags, PR #860's run 50723818590). Each was taken for one added or deleted, evaluating every project below again.
    /// </summary>
    [Fact]
    public async Task An_editorconfig_replaced_or_written_over_is_not_reported_as_added_or_deleted()
    {
        var editorConfig = Path.Combine(_root, ".editorconfig");
        var temporary = Path.Combine(_root, ".editorconfig.tmp");
        await File.WriteAllTextAsync(editorConfig, "root = true\n[*]\n", TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Reported().Any(c => c.ConfigFolders.Contains(_root)));
        lock (_reported)
        {
            _reported.Clear();
        }

        _watcher.OnEvent(editorConfig, structural: true, added: true); // Windows: Deleted
        _watcher.OnEvent(temporary, structural: true, added: true); // and Renamed: the old name, gone
        _watcher.OnEvent(editorConfig, structural: true); // and the new
        _watcher.OnEvent(editorConfig, structural: true, added: true); // macOS: Created, for one written over
        await WaitUntilAsync(() => Reported().Any(c => c.Directories.Contains(_root)));
        Assert.All(Reported(), c => Assert.Empty(c.ConfigFolders));

        // Deleted for good: reported.
        File.Delete(editorConfig);
        _watcher.OnEvent(editorConfig, structural: true, added: true);
        await WaitUntilAsync(() => Reported().Any(c => c.ConfigFolders.Contains(_root)));
    }

    /// <summary>
    /// An <c>.editorconfig</c> that was there before the watch started, written over in place and by an editor's atomic
    /// save, isn't reported as added (macOS raised Created for both); deleted, it is.
    /// </summary>
    [Fact]
    public async Task An_editorconfig_from_before_the_watch_is_reported_only_when_deleted()
    {
        var folder = Path.Combine(_root, "Other");
        Directory.CreateDirectory(folder);
        var editorConfig = Path.Combine(folder, ".editorconfig");
        await File.WriteAllTextAsync(editorConfig, "root = true\n", TestContext.Current.CancellationToken);
        var reported = new List<ProjectWatcher.Changes>();
        List<ProjectWatcher.Changes> Reported()
        {
            lock (reported)
            {
                return [.. reported];
            }
        }

        using var watcher = new ProjectWatcher(changes =>
        {
            lock (reported)
            {
                reported.Add(changes);
            }

            return Task.CompletedTask;
        });
        watcher.Watch(folder, null, []);

        // Written over, in place and by a rename onto it; then a fence, so everything before it has been reported.
        await File.WriteAllTextAsync(editorConfig, "root = true\n[*.cs]\n", TestContext.Current.CancellationToken);
        var temporary = Path.Combine(folder, ".editorconfig.tmp");
        await File.WriteAllTextAsync(temporary, "root = true\n[*]\n", TestContext.Current.CancellationToken);
        File.Move(temporary, editorConfig, overwrite: true);
        Directory.CreateDirectory(Path.Combine(folder, "Fence"));
        await WaitUntilAsync(() => Reported().Any(c => c.Directories.Contains(folder)));
        Assert.All(Reported(), c => Assert.Empty(c.ConfigFolders));

        File.Delete(editorConfig);
        await WaitUntilAsync(() => Reported().Any(c => c.ConfigFolders.Contains(folder)));
    }

    [Fact]
    public async Task Other_changes_are_reported_during_a_restore()
    {
        _watcher.HoldRestoreOutputs();
        File.WriteAllText(_project, "<Project><PropertyGroup /></Project>");
        await WaitUntilAsync(() => Reported().Any(c => c.MSBuildFiles.Any(f => Path.GetFileName(f) == "App.csproj")));
        Assert.Empty(_watcher.TakeRestoreOutputs().MSBuildFiles);
    }

    public ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }
}
