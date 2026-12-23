using Avalonia.Headless.XUnit;

namespace Codalus.Shell.Tests;

/// <summary>Running tasks in the status bar (M22a): their text, a progress bar, cancel, and the IDE's own tasks.</summary>
public sealed class ProgressStatusTests
{
    [AvaloniaFact]
    public async Task A_task_shows_its_text_and_progress_and_can_be_cancelled()
    {
        await using var f = ShellFixture.Create();
        var bar = f.Shell.StatusBar;
        Assert.False(bar.HasProgress);
        Assert.Equal("Ready", bar.DisplayMessage);

        var cancelled = false;
        var task = f.Shell.Workbench.Progress.Begin("Indexing", "Test", () => cancelled = true);
        await ShellFixture.PumpUntil(() => bar.HasProgress);
        Assert.Equal("Indexing…", bar.DisplayMessage);
        Assert.True(bar.IsProgressIndeterminate);
        Assert.True(bar.CanCancelProgress);

        task.Report("Indexing file 3 of 4: Program.cs", 75);
        await ShellFixture.PumpUntil(() => bar.DisplayMessage == "Indexing file 3 of 4: Program.cs");
        Assert.False(bar.IsProgressIndeterminate);
        Assert.Equal(75, bar.ProgressValue);

        // A second task: the newest shows, with the count of the others.
        var other = f.Shell.Workbench.Progress.Begin("Waiting", "Test");
        await ShellFixture.PumpUntil(() => bar.DisplayMessage == "Waiting…  (+1 more)");
        Assert.True(bar.CanCancelProgress); // the first one still can be
        other.End();

        bar.CancelProgressCommand!.Execute(null);
        Assert.True(cancelled);
        await ShellFixture.PumpUntil(() => bar.DisplayMessage.EndsWith("(cancelling)", StringComparison.Ordinal));
        task.End();
        await ShellFixture.PumpUntil(() => !bar.HasProgress && bar.DisplayMessage == "Ready");
    }

    [AvaloniaFact]
    public async Task Loading_projects_and_building_are_tasks_in_the_status_bar()
    {
        await using var f = ShellFixture.Create();
        var seen = new List<string>();
        f.Shell.Workbench.Progress.Changed += (_, _) =>
        {
            lock (seen)
            {
                seen.AddRange(f.Shell.Workbench.Progress.Running.Select(t => t.Message ?? t.Title));
            }
        };

        var folder = f.CopySample("BuildAndRun");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Directory.EnumerateFiles(folder, "*.sln*").First());
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Progress is { Completed: true } && f.Shell.Solutions.Projects.Count == 2, seconds: 240);

        // The project the load is on, as the status bar said it (the progress arrives on the UI thread after the event).
        bool Said()
        {
            lock (seen)
            {
                return seen.Any(s => s.StartsWith("Loading project ", StringComparison.Ordinal) && s.Contains(" of 2: ", StringComparison.Ordinal) && s.EndsWith("proj", StringComparison.Ordinal));
            }
        }

        await ShellFixture.PumpUntil(Said);

        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Progress.Running.All(t => t.Title != "Loading projects"));

        // A build is a cancellable task while it runs.
        var before = f.Shell.Builds.LastBuild;
        await f.RunAsync("build.buildSolution");
        await ShellFixture.PumpUntil(() => f.Shell.StatusBar.HasProgress && f.Shell.StatusBar.DisplayMessage.StartsWith("Building ", StringComparison.Ordinal) || f.Shell.Builds.LastBuild != before, seconds: 120);
        if (f.Shell.Builds.LastBuild == before)
        {
            Assert.True(f.Shell.StatusBar.CanCancelProgress);
        }

        await ShellFixture.PumpUntil(() => f.Shell.Builds.LastBuild is { } b && b != before, seconds: 300);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Progress.Running.All(t => t.Source != "Build"));
    }

    /// <summary>
    /// A solution opened again shows its projects as they were evaluated in the last session and evaluates them again
    /// (ADR 0147): it is loaded at once, and the status bar says "Checking projects" where it said "Loading projects".
    /// </summary>
    [AvaloniaFact]
    public async Task A_solution_opened_again_is_loaded_at_once_and_says_that_its_projects_are_checked()
    {
        await using var f = ShellFixture.Create();
        var seen = new List<string>();
        var checkingWhileLoading = false;
        f.Shell.Workbench.Progress.Changed += (_, _) =>
        {
            lock (seen)
            {
                seen.AddRange(f.Shell.Workbench.Progress.Running.Select(t => t.Message ?? t.Title));
            }
        };
        f.Shell.Solutions.CheckProgressChanged += (_, _) => checkingWhileLoading |= f.Shell.Solutions.Progress is not { Completed: true };

        var folder = f.CopySample("BuildAndRun");
        var solution = Directory.EnumerateFiles(folder, "*.sln*").First();
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);

        // What the build host said and which files it kept, for a wait that ends without what it waits for.
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        f.Shell.Solutions.Log += (_, line) => log.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} {line}");
        var kept = Path.Combine(Codalus.Projects.Protocol.SolutionStateLayout.Directory(solution, isFolder: false), "evaluation");
        DateTime[] Assets() => [.. Directory.EnumerateFiles(folder, "project.assets.json", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc)];
        DateTime[] Kept() => Directory.Exists(kept) ? [.. Directory.EnumerateFiles(kept, "*.json", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc)] : [];
        string Describe() => $"progress {f.Shell.Solutions.Progress}, check {f.Shell.Solutions.CheckProgress}, design-time {f.Shell.Solutions.DesignTimeProgress}, "
                             + $"restore {f.Shell.Solutions.RestoreState}; assets files of {string.Join(", ", Assets().Select(t => $"{t:HH:mm:ss.fff}"))}, "
                             + $"kept evaluations of {string.Join(", ", Kept().Select(t => $"{t:HH:mm:ss.fff}"))}; "
                             + $"the build host said:{Environment.NewLine}{string.Join(Environment.NewLine, log.TakeLast(40))}";

        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Progress is { Completed: true } && f.Shell.Solutions.Projects.Count == 2
                                           && f.Shell.Solutions.DesignTimeProgress is { Completed: true } && f.Shell.Solutions.RestoreState is "succeeded", seconds: 240);
        Assert.Null(f.Shell.Solutions.CheckProgress); // nothing kept yet: evaluated
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Progress.Running.Count == 0, seconds: 120);

        // The restore says it succeeded before the projects it restored are evaluated again, and only that evaluation keeps
        // them as they are with their packages. Opened again in between, nothing kept stands (each project's assets file
        // is newer than the one its kept evaluation knows), the solution loads by evaluating and no check ever starts:
        // that was this test's four-minute timeout, and 3 of 11 runs here (Linux CI, run 51372673268). So it waits
        // for what the second open needs: an evaluation kept for each project, written after the last assets file.
        await ShellFixture.PumpUntil(() => Assets() is { Length: 2 } assets && Kept() is { Length: 2 } entries && entries.Min() >= assets.Max(), seconds: 120, Describe);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.DesignTimeProgress is { Completed: true } && f.Shell.Workbench.Progress.Running.Count == 0, seconds: 120, Describe);
        var first = f.Shell.Solutions.Projects.ToDictionary(p => p.Key, p => p.Value.Items.Length);

        // Opened again (which closes it first): a new session of the build host, as after a restart.
        lock (seen)
        {
            seen.Clear();
        }

        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.CheckProgress is { Completed: true }, seconds: 240, Describe);
        Assert.True(f.Shell.Solutions.Progress is { Completed: true, Kept: true });
        Assert.False(checkingWhileLoading);
        Assert.Equal(first, f.Shell.Solutions.Projects.ToDictionary(p => p.Key, p => p.Value.Items.Length));

        bool Said(string start)
        {
            lock (seen)
            {
                return seen.Any(s => s.StartsWith(start, StringComparison.Ordinal) && s.Contains(" of 2", StringComparison.Ordinal));
            }
        }

        await ShellFixture.PumpUntil(() => Said("Checking project "));
        Assert.False(Said("Loading project "));
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Progress.Running.All(t => t.Title != "Checking projects"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.DesignTimeProgress is { Completed: true }, seconds: 120);
    }
}
