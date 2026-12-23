using System.Runtime.InteropServices;

namespace Codalus.Tests;

/// <summary>
/// The CPU time the calling thread has used: what a speed check measures, so that a busy machine (a CI runner with a
/// load average of 39 on four cores, run 50670535834; the code map layout's 2,000 nodes, run 50695384795) doesn't count
/// the time other processes took from it. Linked into the test projects that measure speed.
/// </summary>
internal static partial class ThreadCpuTime
{
    public static TimeSpan Now()
    {
        if (OperatingSystem.IsWindows())
        {
            return GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user)
                ? TimeSpan.FromTicks(kernel + user)
                : throw new InvalidOperationException("GetThreadTimes failed: " + Marshal.GetLastPInvokeError());
        }

        // CLOCK_THREAD_CPUTIME_ID: 3 on Linux, 16 on macOS.
        var clock = OperatingSystem.IsMacOS() ? 16 : 3;
        return clock_gettime(clock, out var spec) == 0
            ? TimeSpan.FromTicks(spec.Seconds * TimeSpan.TicksPerSecond + spec.Nanoseconds / 100)
            : throw new InvalidOperationException("clock_gettime failed: " + Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int clock_gettime(int clock, out TimeSpec spec);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentThread();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
}
