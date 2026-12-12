using Codalus.Debugging.Host;

namespace Codalus.Debugging.Tests;

/// <summary>
/// Create Dump waits while the dump keeps growing and fails once it stalls: a full dump on macOS is about 5.7 GB, and an
/// Intel Mac runner had written 3.9 GB when a fixed 3 minutes ended it (Intel Mac smoke, run 48707428435).
/// </summary>
public sealed class DumpWaitTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("codalus-dumpwait-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_dump_that_keeps_growing_goes_on_past_the_limit()
    {
        var path = Path.Combine(_dir, "growing.dmp");
        var limit = TimeSpan.FromMilliseconds(1500);
        var write = Task.Run(async () =>
        {
            // Twelve writes 300 ms apart: about 3.6 s in all, past twice the limit, and a write five times as often as
            // the limit, so a slow runner's late timer doesn't read as a stall. A fixed limit ended it after 1.5 s.
            for (var i = 0; i < 12; i++)
            {
                await File.AppendAllTextAsync(path, new string('x', 1024), TestContext.Current.CancellationToken);
                await Task.Delay(300, TestContext.Current.CancellationToken);
            }
        }, TestContext.Current.CancellationToken);

        var waited = System.Diagnostics.Stopwatch.StartNew();
        await Dumps.WhileWritingAsync(write, path, limit, TestContext.Current.CancellationToken);
        Assert.True(write.IsCompletedSuccessfully);
        Assert.True(waited.Elapsed > limit * 2, $"It waited {waited.Elapsed.TotalSeconds:0.0} s, past the limit: the dump grew all along.");
    }

    [Fact]
    public async Task A_dump_that_stops_growing_times_out()
    {
        var path = Path.Combine(_dir, "stalled.dmp");
        await File.WriteAllTextAsync(path, "partial", TestContext.Current.CancellationToken);
        var never = new TaskCompletionSource();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => Dumps.WhileWritingAsync(never.Task, path, TimeSpan.FromMilliseconds(800), TestContext.Current.CancellationToken));
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), $"It took {waited.Elapsed.TotalSeconds:0.0} s to give up on a dump that never grew.");
    }

    [Fact]
    public async Task A_dump_that_never_appears_times_out()
    {
        var never = new TaskCompletionSource();
        await Assert.ThrowsAsync<TimeoutException>(() => Dumps.WhileWritingAsync(never.Task, Path.Combine(_dir, "none.dmp"), TimeSpan.FromMilliseconds(800), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_finished_dump_returns_and_a_cancelled_wait_throws()
    {
        await Dumps.WhileWritingAsync(Task.CompletedTask, Path.Combine(_dir, "done.dmp"), TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Dumps.WhileWritingAsync(new TaskCompletionSource().Task, Path.Combine(_dir, "none.dmp"), TimeSpan.FromMinutes(5), cancel.Token));
    }

    /// <summary>
    /// Before its file appears, createdump's CPU time is its progress: on the Intel Mac runner it walked the program's
    /// memory for over 3 minutes, busy all along, before opening the file (run 48972819811).
    /// </summary>
    [Fact]
    public async Task A_createdump_still_working_before_its_file_appears_goes_on_past_the_limit()
    {
        var path = Path.Combine(_dir, "working.dmp");
        var limit = TimeSpan.FromMilliseconds(1500);
        var busy = System.Diagnostics.Stopwatch.StartNew(); // CPU time that grows with the clock: a createdump that works
        var write = Task.Run(async () =>
        {
            await Task.Delay(limit * 1.6, TestContext.Current.CancellationToken); // past the limit with no file
            await File.WriteAllTextAsync(path, "dump", TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        var waited = System.Diagnostics.Stopwatch.StartNew();
        await Dumps.WhileWritingAsync(write, path, limit, TestContext.Current.CancellationToken, () => busy.Elapsed);
        Assert.True(write.IsCompletedSuccessfully);
        Assert.True(waited.Elapsed > limit, $"It waited {waited.Elapsed.TotalSeconds:0.0} s, past the limit: createdump worked all along.");
    }

    [Fact]
    public async Task A_createdump_that_works_but_never_writes_fails_by_three_times_the_limit()
    {
        var limit = TimeSpan.FromMilliseconds(1500);
        var busy = System.Diagnostics.Stopwatch.StartNew();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            Dumps.WhileWritingAsync(new TaskCompletionSource().Task, Path.Combine(_dir, "never.dmp"), limit, TestContext.Current.CancellationToken, () => busy.Elapsed));
        Assert.True(waited.Elapsed >= limit * 2, $"It gave up after {waited.Elapsed.TotalSeconds:0.0} s, while createdump still worked.");
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), $"It took {waited.Elapsed.TotalSeconds:0.0} s to give up on a createdump that never wrote.");
    }

    [Fact]
    public async Task A_createdump_that_stops_working_before_its_file_appears_times_out_at_the_limit()
    {
        var limit = TimeSpan.FromSeconds(3); // working, it would go on to 9 s
        var waited = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            Dumps.WhileWritingAsync(new TaskCompletionSource().Task, Path.Combine(_dir, "idle.dmp"), limit, TestContext.Current.CancellationToken, () => TimeSpan.FromSeconds(3)));
        Assert.True(waited.Elapsed < limit * 2, $"It waited {waited.Elapsed.TotalSeconds:0.0} s for a createdump whose CPU time never grew.");
    }

    /// <summary>A createdump that timed out is named by its main thread's innermost frames, read from macOS's sample report.</summary>
    [Fact]
    public void A_sample_report_names_the_main_threads_innermost_frames()
    {
        string[] report =
        [
            "Analysis of sampling createdump (pid 4242) every 10 milliseconds",
            "",
            "Call graph:",
            "    176 Thread_1   DispatchQueue_1: com.apple.main-thread  (serial)",
            "    + 176 start  (in dyld) + 3056  [0x7ff81b7ba530]",
            "    +   176 main  (in createdump) + 412  [0x10a2b3c4d]",
            "    +     176 CrashInfo::GatherCrashInfo(bool)  (in createdump) + 88  [0x10a2b3c50]",
            "    +       176 mach_msg  (in libsystem_kernel.dylib) + 19  [0x7ff81bb1de3b]",
            "    176 Thread_2",
            "    + 176 thread_start  (in libsystem_pthread.dylib) + 15  [0x7ff81bb5bb7b]",
            "",
        ];

        Assert.Equal(
            "main thread: mach_msg  (in libsystem_kernel.dylib) + 19 ← CrashInfo::GatherCrashInfo(bool)  (in createdump) + 88 ← main  (in createdump) + 412 ← start  (in dyld) + 3056",
            Dumps.MainThreadTop(report));
        Assert.Equal("no stack read", Dumps.MainThreadTop(["nothing here"]));
    }
}
