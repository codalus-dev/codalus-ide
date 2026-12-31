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

    /// <summary>
    /// On Windows <c>.codalus</c> is hidden when its state is first made, whether the folder is new or came with the
    /// repository (issue 1015), and stays shown for somebody who shows it again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_codalus_folder_is_hidden_once_on_Windows(bool shared)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has a hidden attribute: a name with a dot is hidden elsewhere.");
        var folder = Path.Combine(_root, SolutionStateLayout.FolderName);
        var settings = Path.Combine(folder, "settings.json");
        if (shared)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(settings, "{}");
        }

        var state = Path.GetDirectoryName(SolutionStateLayout.EnsureDirectory(Path.Combine(_root, "App.slnx"), isFolder: false))!;
        Assert.True(IsHidden(folder));
        Assert.False(IsHidden(state));
        File.WriteAllText(settings, "{ }"); // the files in it are written as before
        Assert.False(IsHidden(settings));

        File.SetAttributes(folder, FileAttributes.Directory);
        SolutionStateLayout.EnsureDirectory(Path.Combine(_root, "App.slnx"), isFolder: false);
        SolutionStateLayout.EnsureDirectory(Path.Combine(_root, "Other.slnx"), isFolder: false);
        Assert.False(IsHidden(folder));
    }

    /// <summary>Before 1.9 only <c>state</c> was hidden: a solution opened with an earlier version gets the same, once.</summary>
    [Fact]
    public void A_codalus_folder_of_an_earlier_version_is_hidden_once_on_Windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has a hidden attribute: a name with a dot is hidden elsewhere.");
        var folder = Path.Combine(_root, SolutionStateLayout.FolderName);
        var state = Directory.CreateDirectory(SolutionStateLayout.Root(_root)).FullName;
        File.SetAttributes(state, FileAttributes.Directory | FileAttributes.Hidden);

        SolutionStateLayout.EnsureDirectory(_root, isFolder: true);
        Assert.True(IsHidden(folder));
        Assert.False(IsHidden(state));

        File.SetAttributes(folder, FileAttributes.Directory);
        SolutionStateLayout.EnsureDirectory(_root, isFolder: true);
        Assert.False(IsHidden(folder));
    }

    private static bool IsHidden(string path) => (File.GetAttributes(path) & FileAttributes.Hidden) != 0;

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
