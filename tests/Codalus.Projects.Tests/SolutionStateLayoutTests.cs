using Codalus.Projects.Protocol;

namespace Codalus.Projects.Tests;

/// <summary>The solution's state folder (ADR 0070) on its own.</summary>
public sealed class SolutionStateLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-statelayout-" + Guid.NewGuid().ToString("N"));

    public SolutionStateLayoutTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// The build host keeps the evaluations in the background while it saves the unloaded projects: both create the folder
    /// the first time, and one's temporary file went away under the other (Linux CI, run 51508678597).
    /// </summary>
    [Fact]
    public async Task The_state_folder_can_be_created_by_several_writers_at_once()
    {
        for (var i = 0; i < 100; i++)
        {
            var solution = Path.Combine(_root, i.ToString(System.Globalization.CultureInfo.InvariantCulture), "App.slnx");
            await AtOnceAsync(_ => SolutionStateLayout.EnsureDirectory(solution, isFolder: false));

            var state = SolutionStateLayout.Root(Path.GetDirectoryName(solution)!);
            Assert.Contains("*", File.ReadAllLines(Path.Combine(state, ".gitignore")));
            Assert.Equal([".gitignore"], Directory.EnumerateFiles(state).Select(Path.GetFileName)); // no temporary file left
        }
    }

    private static Task AtOnceAsync(Action<int> write)
    {
        const int Writers = 4;
        var barrier = new Barrier(Writers);
        return Task.WhenAll(Enumerable.Range(0, Writers).Select(n => Task.Factory.StartNew(
            () =>
            {
                barrier.SignalAndWait(TestContext.Current.CancellationToken);
                write(n);
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));
    }
}
