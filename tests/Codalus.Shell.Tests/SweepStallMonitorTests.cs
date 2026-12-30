using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Codalus.Shell.Infrastructure;

namespace Codalus.Shell.Tests;

/// <summary>
/// The stall monitor of the command sweep (and of the tests that use it) measures the UI thread only. It timed the
/// thread pool's queue as well, so a pool busy with blocking work read as a stalled UI thread: HotReloadRestartTests
/// failed on Linux CI with 790 and 966 ms while the UI thread answered within 60 ms.
/// </summary>
/// <remarks>It blocks the thread pool for a while, so it runs alone, after the tests that run in parallel.</remarks>
[Collection(PoolBlockingTests.Name)]
public sealed class SweepStallMonitorTests
{
    /// <summary>
    /// The Intel Mac's smoke: two short collections' pause (run 51602879695), one of 1950 ms that kept 3 MB (51768912502),
    /// a UI thread left without a core (51746998837, 49837680159), and one left asleep by an idle machine (52705725405).
    /// Anywhere else all of a wait counts.
    /// </summary>
    [Theory]
    [InlineData(1030, 967, 0, null, null, false, 1000, true, false)]
    [InlineData(1030, 967, 0, null, null, false, 1000, false, true)] // any other machine: a pause counts
    [InlineData(1030, 967, 1, null, null, false, 1000, true, true)] // a gen2 collection: the app's heap, not the machine
    [InlineData(1600, 500, 0, null, null, false, 1000, true, true)] // the command's own work is over the limit too
    [InlineData(2190, 1966, 0, null, null, false, 2000, true, false)]
    [InlineData(5100, 4900, 0, null, null, false, 2000, true, true)] // a hang, whatever the machine does
    [InlineData(2785, 34, 0, 784.0, 100.0, false, 2000, true, false)]
    [InlineData(2785, 34, 0, 784.0, 100.0, false, 2000, false, true)] // any other machine: a busy one's delays count
    [InlineData(2038, 28, 0, 100.0, 100.0, false, 2000, true, false)]
    [InlineData(2785, 34, 0, 784.0, 60.0, false, 2000, true, true)] // cores were free: the UI thread was blocked
    [InlineData(2785, 34, 0, 2400.0, 100.0, false, 2000, true, true)] // it ran for too long itself
    [InlineData(2785, 34, 0, null, 100.0, false, 2000, true, true)] // its time couldn't be read
    [InlineData(1069, 15, 0, 9.0, 12.0, true, 1000, true, false)] // macOS left it asleep in its event wait (run 52705725405)
    [InlineData(1069, 15, 0, 9.0, 12.0, true, 1000, false, true)] // on any other machine that counts
    [InlineData(1069, 15, 0, 9.0, 12.0, false, 1000, true, true)] // blocked in the app's code: it wasn't in its event wait
    [InlineData(5100, 0, 0, 9.0, 12.0, true, 1000, true, true)] // a hang, asleep or not
    [InlineData(990, 0, 0, null, null, false, 1000, false, false)]
    public void Where_the_machine_starves_threads_only_the_apps_own_part_of_a_wait_counts(double stall, double gcPause, int gen2, double? uiRan, double? coresBusy, bool leftAsleep, int limit, bool starves, bool fails) =>
        Assert.Equal(fails, SmokeTest.SweepStalledTooLong(stall, gcPause, gen2, uiRan, coresBusy, leftAsleep, TimeSpan.FromMilliseconds(limit), starves));

    /// <summary>The sweep's first command was timed while the builds of the step before still had every core (run 51746998837).</summary>
    [Theory]
    [InlineData(new[] { 10, 10, 100 }, 2, null)] // quiet from the start: two polls
    [InlineData(new[] { 100, 100, 20, 100, 30, 40, 100 }, 6, null)] // one gap in a build isn't its end
    [InlineData(new[] { 100, 90, 20, 95, 100, 98, 97 }, 7, 97.0)] // it never is: how busy it still was
    public async Task The_sweep_starts_once_the_machine_is_quiet(int[] percents, int polls, double? stillBusy)
    {
        var (busy, total, polled) = (0L, 0L, 0);
        var answer = await SmokeTest.QuietMachineAsync(
            () => (busy, total),
            () =>
            {
                busy += percents[polled++];
                total += 100;
                return Task.CompletedTask;
            },
            percents.Length);
        Assert.Equal(stillBusy, answer);
        Assert.Equal(polls, polled);
        Assert.Null(await SmokeTest.QuietMachineAsync(() => null, () => Task.CompletedTask, 60)); // can't be told: no wait
    }

    [AvaloniaFact]
    public async Task A_busy_thread_pool_is_not_a_stalled_UI_thread_and_a_blocked_UI_thread_is()
    {
        var stall = new SmokeTest.SweepStallMonitor();
        try
        {
            // A blocking GC stops every thread, the UI thread too, and the monitor counts it, as the command sweep
            // should: in a full shell-1 run on Windows (4 cores) a 663 ms and a 752 ms collection were all but the
            // whole "stall" (runs 48698321572, 48140368111). The heap the earlier tests left is collected first, and
            // the pool's part is the stall without the GC's pause.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await PumpForAsync(TimeSpan.FromMilliseconds(200));
            stall.Reset();

            // Every pool thread blocked for 1.5 s, and more work queued behind them (ending process trees, waiting for
            // a program's output): the pool adds threads slowly, so a continuation queued there waits about that long.
            using var release = new ManualResetEventSlim();
            var phase = Stopwatch.StartNew();
            var blockers = Enumerable.Range(0, Environment.ProcessorCount * 4).Select(_ => Task.Run(() => release.Wait(TimeSpan.FromSeconds(10)))).ToArray();
            long released = 0;
            var releaser = new Thread(() =>
            {
                Thread.Sleep(1500);
                Interlocked.Exchange(ref released, phase.ElapsedMilliseconds);
                release.Set();
            }) { IsBackground = true };
            releaser.Start();
            await PumpForAsync(TimeSpan.FromMilliseconds(1800));
            await Task.WhenAll(blockers);
            var unblocked = phase.ElapsedMilliseconds;
            await PumpForAsync(TimeSpan.FromMilliseconds(100));

            // A 5.1 s stall here in a full local run (4 cores, every shell test before it) that passes alone: the
            // releaser's wake-up and the phase's length say whether the whole process was starved or the UI thread ran
            // something, and the job and GC pause what (docs/ci-flakes.md).
            Assert.True(stall.MaxMilliseconds - stall.GcPauseOfMaxMilliseconds < 500,
                $"A busy thread pool read as a UI stall of {stall.MaxMilliseconds:0} ms ({stall.GcPauseOfMaxMilliseconds:0} ms of it GC; the UI thread ran {stall.JobOfMax ?? "nothing sampled"}; "
                + $"{stall.Probes} probe(s)). The releaser woke after {Interlocked.Read(ref released)} ms of its 1500, the blockers ended after {unblocked} ms and the phase took {phase.ElapsedMilliseconds} ms; "
                + $"the pool has {ThreadPool.ThreadCount} thread(s) and {ThreadPool.PendingWorkItemCount} queued item(s) on {Environment.ProcessorCount} core(s).");

            // The UI thread itself blocked: that is a stall.
            stall.Reset();
            Assert.Null(BlockUntilMeasured(stall, 700));
            await PumpUntilRecordedAsync(stall);
            Assert.True(stall.MaxMilliseconds >= 400, $"The UI thread was blocked for 700 ms, but the monitor saw {stall.MaxMilliseconds:0} ms.");
        }
        finally
        {
            stall.Stop();
        }
    }

    [AvaloniaFact]
    public async Task A_stall_names_the_posted_job_the_UI_thread_spent_it_on()
    {
        var stall = new SmokeTest.SweepStallMonitor();
        try
        {
            await PumpForAsync(TimeSpan.FromMilliseconds(200));
            stall.Reset();

            // Posted from another thread, as a workbench event's handler is: a job of the dispatcher's queue.
            var clock = Stopwatch.StartNew();
            var ui = Environment.CurrentManagedThreadId;
            string? ran = null;
            string? unmeasured = null;
            await Task.Run(() => Ui.Post(() =>
            {
                var started = clock.ElapsedMilliseconds;
                unmeasured = BlockUntilMeasured(stall, 700);
                ran = $"from {started} to {clock.ElapsedMilliseconds} ms on thread {Environment.CurrentManagedThreadId} (the UI thread is {ui}, UI access {Dispatcher.UIThread.CheckAccess()})";
            }));
            var posted = clock.ElapsedMilliseconds;
            await PumpForAsync(TimeSpan.FromMilliseconds(100));
            Assert.True(ran is not null, $"The job didn't run (posted after {posted} ms).");
            Assert.Null(unmeasured);
            await PumpUntilRecordedAsync(stall);

            Assert.True(stall.MaxMilliseconds >= 400,
                $"The UI thread was blocked for 700 ms, but the monitor saw {stall.MaxMilliseconds:0} ms in {stall.Probes} probe(s). Posted after {posted} ms; the job ran {ran ?? "never"}.");
            Assert.StartsWith("the job posted at SweepStallMonitorTests.cs:", stall.JobOfMax);
        }
        finally
        {
            stall.Stop();
        }
    }

    [AvaloniaFact]
    public async Task A_stall_says_how_much_of_it_the_UI_thread_ran_and_how_busy_the_machine_was()
    {
        var stall = new SmokeTest.SweepStallMonitor();
        try
        {
            await PumpForAsync(TimeSpan.FromMilliseconds(200));
            stall.Reset();

            // The UI thread busy for 700 ms (layout, a command's own work): it ran on a core for most of the wait.
            Assert.Null(BlockUntilMeasured(stall, 700, spin: true));
            await PumpUntilRecordedAsync(stall);
            // macOS reads no page faults (Mach's thread_info and host_statistics give the rest, macOS CI run 46511221495).
            var faults = OperatingSystem.IsMacOS() ? string.Empty : @", \d+ (page fault\(s\) in the process|major page fault\(s\) on the UI thread)";
            // A machine 90% busy or more also names its busiest processes (M68d): the macOS runner's were 97% busy while
            // this test spun its UI thread (develop's run 50267967392).
            var match = System.Text.RegularExpressions.Regex.Match(stall.CpuOfMax ?? string.Empty, @"^the UI thread ran (\d+) ms of it \((\d+) ms in the kernel\), the machine's cores were (\d+)% busy" + faults + "(; the busiest processes: .+)?$");
            Assert.True(match.Success, $"The stall of {stall.MaxMilliseconds:0} ms said: {stall.CpuOfMax ?? "nothing"}.");
            var ran = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var kernel = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            var busy = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(ran >= 200 && ran <= stall.MaxMilliseconds + 50, $"The UI thread spun for 700 ms of a {stall.MaxMilliseconds:0} ms stall: {stall.CpuOfMax}.");

            // A spin in the app's own code is user time, not the kernel's (the Intel Mac's stalls, run 49586618813, ran
            // hundreds of ms in what every sample showed as the run loop's mach_msg wait: this tells the two apart).
            Assert.True(kernel * 2 <= ran, $"The UI thread spun in user code, yet the kernel had most of it: {stall.CpuOfMax}.");
            Assert.InRange(busy, 0, 100);
        }
        finally
        {
            stall.Stop();
        }
    }

    [AvaloniaFact]
    public async Task A_stall_asleep_says_where_the_UI_thread_slept_and_what_every_thread_did()
    {
        var stall = new SmokeTest.SweepStallMonitor();
        try
        {
            await PumpForAsync(TimeSpan.FromMilliseconds(200));
            stall.Reset();

            // The UI thread asleep on a lock from the probe's first sample on, as in the WSL sweeps' stalls (ThreadStack),
            // until the monitor has sampled it four times: the third sample reads the stacks.
            using var release = new ManualResetEventSlim();
            var sampled = Task.Run(() =>
            {
                try
                {
                    if (!SpinWait.SpinUntil(() => stall.ProbePending, TimeSpan.FromSeconds(30)))
                    {
                        return "No probe of the monitor waited for the blocked UI thread in 30 s.";
                    }

                    var samples = stall.SamplesTaken;
                    return SpinWait.SpinUntil(() => stall.SamplesTaken >= samples + 4, TimeSpan.FromSeconds(30))
                        ? null
                        : $"The monitor took {stall.SamplesTaken - samples} sample(s) of the blocked UI thread in 30 s.";
                }
                finally
                {
                    release.Set();
                }
            });
            release.Wait(TimeSpan.FromSeconds(70));
            Assert.Null(await sampled);
            await PumpUntilRecordedAsync(stall);
            Assert.False(stall.LeftAsleepInMax); // asleep in the app's own code, not in macOS's event wait

            if (OperatingSystem.IsMacOS())
            {
                // Mach's run state: the UI thread waiting on the lock (S), as Linux's kernel says; no stack on macOS.
                Assert.Contains("; in the kernel S", stall.JobOfMax ?? $"nothing (a stall of {stall.MaxMilliseconds:0} ms)", StringComparison.Ordinal);
                Assert.Null(stall.StackOfMax);
                return;
            }

            if (!OperatingSystem.IsLinux())
            {
                Assert.Null(stall.StackOfMax); // read on Linux only
                return;
            }

            Assert.Matches(@"^system call \d+ at \S+; on its stack .*\.so[.\d]*\+0x[0-9a-f]+", stall.StackOfMax ?? $"nothing (a stall of {stall.MaxMilliseconds:0} ms: {stall.JobOfMax})");
            Assert.Matches(@" in _*futex", stall.ThreadsOfMax ?? "nothing"); // the kernel's own function: futex_wait_queue, __futex_wait since 6.18
            Assert.Contains("; on its stack ", stall.ThreadsOfMax, StringComparison.Ordinal);
        }
        finally
        {
            stall.Stop();
        }
    }

    /// <summary>
    /// Blocks the UI thread (the caller) until a probe of the monitor waits for it and the monitor has sampled what it runs
    /// three times, then for <paramref name="milliseconds"/> more. A block of a fixed length isn't enough: the monitor
    /// probes every 20 ms and samples every 100 ms, but its thread can wake hundreds of milliseconds late on a loaded
    /// runner (macOS CI, job 122325528410: 2.7 s where the test takes 1.2 s), which could miss a block of 700 ms.
    /// </summary>
    /// <param name="spin">Busy the thread through the block instead of sleeping it (a stall in its own work).</param>
    /// <returns>Why the monitor didn't measure the block, or null (a posted job can't fail the test itself).</returns>
    private static string? BlockUntilMeasured(SmokeTest.SweepStallMonitor stall, int milliseconds, bool spin = false)
    {
        if (!SpinWait.SpinUntil(() => stall.ProbePending, TimeSpan.FromSeconds(30)))
        {
            return $"No probe of the monitor waited for the blocked UI thread in 30 s ({stall.Probes} answered since the reset).";
        }

        var samples = stall.SamplesTaken;
        if (!SpinWait.SpinUntil(() => stall.SamplesTaken >= samples + 3, TimeSpan.FromSeconds(30)))
        {
            return $"The monitor took {stall.SamplesTaken - samples} sample(s) of the blocked UI thread in 30 s.";
        }

        if (spin)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                Thread.SpinWait(1000);
            }
        }
        else
        {
            Thread.Sleep(milliseconds);
        }

        return null;
    }

    /// <summary>
    /// Runs the dispatcher's jobs until the monitor has recorded every probe sent so far, the one that waited for the
    /// block among them (or 30 s). The probe is answered when the block ends, but the monitor's thread records its wait
    /// only when it next wakes, which can be hundreds of milliseconds later on a loaded runner: 300 ms of pumping after a
    /// 700 ms block read 0 ms on macOS CI (job 122325528410), and the monitor had recorded only the probe before it.
    /// </summary>
    private static async Task PumpUntilRecordedAsync(SmokeTest.SweepStallMonitor stall)
    {
        var sent = stall.ProbesSent;
        var clock = Stopwatch.StartNew();
        while (stall.ProbesRecorded < sent && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await PumpForAsync(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Runs the dispatcher's jobs for a while without blocking the UI thread between them (no pool timer needed).</summary>
    private static async Task PumpForAsync(TimeSpan duration)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < duration)
        {
            Dispatcher.UIThread.RunJobs();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        }
    }
}

/// <summary>Tests that block the thread pool: alone, after the parallel ones.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PoolBlockingTests
{
    public const string Name = "Tests that block the thread pool";
}
