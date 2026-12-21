using System.Runtime.InteropServices;
using System.Text;
using Codalus.Rpc;
using Codalus.Workbench.Projects;

namespace Codalus.Projects.Tests;

/// <summary>
/// The build host doesn't expand items whose condition is false (<c>ProjectLoading</c>). MSBuild's <c>Project</c> does
/// by default, and the Android workload, imported into every project once installed, has
/// <c>$(MonoAndroidResourcePrefix)\*\*.xml</c> under <c>'$(MonoAndroidResourcePrefix)' != ''</c>: outside Android
/// projects that is <c>/*/*.xml</c>, a walk of the root folder and of each folder in it. On macOS it opened <c>/home</c>,
/// an automount the privacy system treats as a network volume, and evaluation waited on its prompt (found on the Mac with
/// samples/BuildAndRun). The CLI's evaluation never expanded them.
/// </summary>
public sealed partial class FalseConditionItemsTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(90);
    private readonly string _root = Path.Combine(Codalus.Platform.RealPath.Resolve(Path.GetTempPath()), "codalus-falsecondition-" + Guid.NewGuid().ToString("N"));
    private SolutionService _service = null!;

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(s_timeout).Token).Token;

    public ValueTask InitializeAsync()
    {
        // The fixture inherits nothing from the repository, as in samples/.
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), "<Project />");
        Codalus.Tests.FixtureSdk.Pin(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>");
        _service = new SolutionService(() => BuildHostIntegrationTests.HostAssemblyPath, new SupervisionPolicy { InitialBackoff = TimeSpan.FromMilliseconds(50) });
        _service.Log += (_, line) => Console.Error.WriteLine("[host] " + line);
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

    [Fact]
    public async Task Opening_a_solution_opens_no_folder_that_only_an_item_with_a_false_condition_names()
    {
        // inotify reports every open of a watched folder, whatever the file system does with access times. The code under
        // test is the same on every OS.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Watches a folder's opens with inotify, which only Linux has.");

        // A folder outside the solution, which only the item below names, as the workload's pattern named the root folder.
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(Path.Combine(outside, "values"));
        File.WriteAllText(Path.Combine(outside, "values", "strings.xml"), "<resources />");
        var solution = Path.Combine(_root, "Solution");
        var project = Path.Combine(solution, "Lib", "Lib.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        File.WriteAllText(project, $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <!-- As the Android workload's AutoImport.props: a resource pattern only for projects that set the prefix. -->
              <ItemGroup Condition="'$(ResourcePrefix)' != ''">
                <None Include="{{outside}}/*/*.xml" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(solution, "Lib", "Class1.cs"), "public class Class1 { }");
        var slnx = Path.Combine(solution, "Solution.slnx");
        File.WriteAllText(slnx, """<Solution><Project Path="Lib/Lib.csproj" /></Solution>""");

        using var watch = new FolderOpens(outside, Path.Combine(outside, "values"));
        await _service.OpenAsync(slnx, trusted: true, restore: false, Timeout());
        await WaitUntilAsync(() => _service.Progress is { Completed: true } && _service.Projects.TryGetValue(project, out var p) && p.State != Protocol.ProjectStates.Loading);
        Assert.Equal(Protocol.ProjectStates.Loaded, _service.Projects[project].State);

        // Run information evaluates the project again, in a collection of its own.
        Assert.Equal(project, (await _service.GetRunInfoAsync(project, Timeout())).Path);

        var opened = watch.Read();
        Assert.True(opened.Count == 0, "The build host opened what only an item with a false condition names:\n" + string.Join('\n', opened.Distinct()));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(s_timeout);
        while (!condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    /// <summary>The opens of folders (and of the files in them) since it started watching them: Linux's inotify.</summary>
    private sealed partial class FolderOpens : IDisposable
    {
        private const int InNonblock = 0x800; // O_NONBLOCK
        private const int InCloexec = 0x80000; // O_CLOEXEC
        private const uint InOpen = 0x20;
        private const uint InIsdir = 0x40000000;
        private readonly int _fd;
        private readonly Dictionary<int, string> _folders = [];

        public FolderOpens(params string[] folders)
        {
            _fd = inotify_init1(InNonblock | InCloexec);
            Assert.True(_fd >= 0, "inotify_init1 failed: " + Marshal.GetLastPInvokeError());
            foreach (var folder in folders)
            {
                var wd = inotify_add_watch(_fd, folder, InOpen);
                Assert.True(wd >= 0, $"inotify_add_watch({folder}) failed: " + Marshal.GetLastPInvokeError());
                _folders[wd] = folder;
            }
        }

        /// <summary>What was opened: a folder, or a file in it.</summary>
        public List<string> Read()
        {
            var opened = new List<string>();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = (int)read_events(_fd, buffer, buffer.Length)) > 0)
            {
                // struct inotify_event { int wd; uint32_t mask; uint32_t cookie; uint32_t len; char name[len]; }
                for (var offset = 0; offset < read;)
                {
                    var wd = BitConverter.ToInt32(buffer, offset);
                    var mask = BitConverter.ToUInt32(buffer, offset + 4);
                    var length = BitConverter.ToInt32(buffer, offset + 12);
                    var name = Encoding.UTF8.GetString(buffer, offset + 16, length).TrimEnd('\0');
                    var folder = _folders.GetValueOrDefault(wd, "?");
                    opened.Add((name.Length == 0 ? folder : Path.Combine(folder, name)) + ((mask & InIsdir) != 0 ? " (folder)" : string.Empty));
                    offset += 16 + length;
                }
            }

            return opened;
        }

        public void Dispose() => Assert.Equal(0, close(_fd));

        [LibraryImport("libc", SetLastError = true)]
        private static partial int inotify_init1(int flags);

        [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int inotify_add_watch(int fd, string path, uint mask);

        [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
        private static partial nint read_events(int fd, byte[] buffer, nint count);

        [LibraryImport("libc")]
        private static partial int close(int fd);
    }
}
