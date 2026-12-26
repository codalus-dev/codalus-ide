using System.Collections.Concurrent;
using Codalus.LanguageServices.Protocol;
using Diagnostic = Codalus.LanguageServices.Protocol.Diagnostic;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// A project unchanged since the last session (M34c) is taken by its key, which only asks the file system about its
/// files; its version, which reads and parses them, follows the pass (<c>DiagnosticsService.VersionsLaterAsync</c>): a
/// solution opened again publishes its diagnostics and is ready before any document is read. A file written between
/// the two is found when the keys are asked again, and its project compiles.
/// </summary>
public sealed class VersionsAfterThePassTests : IAsyncLifetime
{
    private const string LibWarning = "namespace Lib; public static class Warnings { static void M() { int unused = 1; } }";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-versions-" + Guid.NewGuid().ToString("N"));

    private string LibFile => Path.Combine(_root, "Lib", "Warnings.cs");

    private string AppFile => Path.Combine(_root, "App", "Closed.cs");

    public ValueTask InitializeAsync()
    {
        Write("Lib/Warnings.cs", LibWarning);
        Write("App/Closed.cs", "namespace App; static class Closed { static string Name => typeof(Lib.Warnings).Name; static void M() { int alsoUnused = 2; } }");
        Directory.CreateDirectory(Path.Combine(_root, "Lib", "obj"));
        Directory.CreateDirectory(Path.Combine(_root, "App", "obj"));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Projects_unchanged_since_the_last_session_are_published_before_their_documents_are_read()
    {
        await FirstSessionAsync();

        using var second = new Session(Projects());
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Diagnostics.BeforeVersionsLater = () => hold.Task;
        second.Diagnostics.ScheduleBackground(TimeSpan.Zero);
        await LanguageFixture.WaitUntilAsync(() => second.Logged("2 since the last session, 0 compiled") && second.Completed == 1, TimeSpan.FromSeconds(60), second.Describe);

        // Published and complete, and not one document has been read; the two projects have no version yet.
        Assert.Contains(second.For(LibFile), d => d.Code == "CS0219");
        Assert.Contains(second.For(AppFile), d => d.Code == "CS0219");
        Assert.DoesNotContain(second.Workspace.CurrentSolution.Projects.SelectMany(p => p.Documents), d => d.TryGetTextVersion(out _));
        Assert.Equal((2, 2), second.Diagnostics.PassState);

        // Then their documents are read for their versions, which the next pass compares.
        hold.SetResult();
        await LanguageFixture.WaitUntilAsync(() => second.Logged("2 project(s) unchanged since the last session read in"), TimeSpan.FromSeconds(60), second.Describe);
        Assert.Equal((2, 0), second.Diagnostics.PassState);
        // The version a read leaves, not the text: on Windows Roslyn moves a text it has read to temporary storage and
        // keeps it in memory only until the next garbage collection (Windows CI, run 51896669128).
        Assert.All(second.Workspace.CurrentSolution.Projects.SelectMany(p => p.Documents), d => Assert.True(d.TryGetTextVersion(out _)));
        Assert.Equal(1, second.Completed); // nothing changed: no pass followed
    }

    [Fact]
    public async Task A_file_written_after_the_pass_looked_at_it_and_before_it_is_read_compiles_its_project()
    {
        await FirstSessionAsync();

        using var second = new Session(Projects());
        second.Diagnostics.BeforeVersionsLater = () =>
        {
            // Read now, the file would give Lib the version of this text beside the last session's diagnostics.
            File.WriteAllText(LibFile, LibWarning.Replace("int unused = 1;", "int unused = 1; int another = 2;", StringComparison.Ordinal));
            File.SetLastWriteTimeUtc(LibFile, DateTime.UtcNow.AddSeconds(5));
            return Task.CompletedTask;
        };
        second.Diagnostics.ScheduleBackground(TimeSpan.Zero);

        // Lib's key changed, and App's with it: neither keeps the last session's diagnostics, and both compile.
        await LanguageFixture.WaitUntilAsync(() => second.Logged("2 project(s) changed while the solution opened"), TimeSpan.FromSeconds(60), second.Describe);
        await LanguageFixture.WaitUntilAsync(() => second.For(LibFile).Count(d => d.Code == "CS0219") == 2, TimeSpan.FromSeconds(60), second.Describe);
        await LanguageFixture.WaitUntilAsync(() => second.Diagnostics.PassState == (2, 0), TimeSpan.FromSeconds(60), second.Describe);
        Assert.Contains(second.For(AppFile), d => d.Code == "CS0219");
    }

    /// <summary>The first session compiles both projects and writes their state next to their compiler output.</summary>
    private async Task FirstSessionAsync()
    {
        using var first = new Session(Projects());
        first.Diagnostics.ScheduleBackground(TimeSpan.Zero);
        await LanguageFixture.WaitUntilAsync(() => first.Logged("0 since the last session, 2 compiled") && first.Completed == 1, TimeSpan.FromSeconds(120), first.Describe);
        Assert.Contains(first.For(LibFile), d => d.Code == "CS0219");
        Assert.Equal((2, 0), first.Diagnostics.PassState);
        Assert.True(File.Exists(Path.Combine(_root, "Lib", "obj", LanguageStateCache.StateFile)));
        Assert.True(File.Exists(Path.Combine(_root, "App", "obj", LanguageStateCache.StateFile)));
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private ProjectData[] Projects() => [Project("Lib", ["Warnings.cs"]), Project("App", ["Closed.cs"], ["Lib"])];

    private ProjectData Project(string name, string[] sources, string[]? projectReferences = null)
    {
        var directory = Path.Combine(_root, name);
        var output = Path.Combine(directory, "obj", name + ".dll");
        var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll");
        string[] arguments =
        [
            "/target:library", "/nullable:enable", $"/out:{output}",
            .. framework.Select(p => $"/reference:{p}"),
            .. (projectReferences ?? []).Select(r => $"/reference:{Path.Combine(_root, r, "obj", r + ".dll")}"),
            .. sources,
        ];
        return new ProjectData(Path.Combine(directory, name + ".csproj"), name, "C#", "net10.0", arguments, output, null,
            [.. (projectReferences ?? []).Select(r => Path.Combine(_root, r, r + ".csproj"))]);
    }

    /// <summary>A workspace with the projects and its diagnostics service, as the language host makes them.</summary>
    private sealed class Session : IDisposable
    {
        private readonly ConcurrentDictionary<string, Diagnostic[]> _published = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<string> _log = new();
        private int _completed;

        public Session(ProjectData[] projects)
        {
            Workspace.UpdateProjects(projects);
            Diagnostics = new DiagnosticsService(Workspace, new AnalysisSolution(Workspace, _log.Enqueue), p =>
            {
                _published[p.Uri] = p.Diagnostics;
                return Task.CompletedTask;
            }, _log.Enqueue);
            Diagnostics.BackgroundPassCompleted += (_, _, complete) =>
            {
                if (complete)
                {
                    Interlocked.Increment(ref _completed);
                }
            };
        }

        public WorkspaceManager Workspace { get; } = new();

        public DiagnosticsService Diagnostics { get; }

        /// <summary>The passes over the whole solution that have completed.</summary>
        public int Completed => Volatile.Read(ref _completed);

        public Diagnostic[] For(string path) => _published.GetValueOrDefault(DocumentUris.FromPath(path)) ?? [];

        public bool Logged(string text) => _log.Any(l => l.Contains(text, StringComparison.Ordinal));

        public string Describe() => Environment.NewLine + string.Join(Environment.NewLine, _log.TakeLast(30));

        public void Dispose()
        {
            Diagnostics.Dispose();
            Workspace.Dispose();
        }
    }
}
