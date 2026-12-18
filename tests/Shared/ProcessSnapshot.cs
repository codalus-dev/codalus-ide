using System.Diagnostics;
using System.Globalization;

namespace Codalus.Tests;

/// <summary>
/// What a process a test is waiting on is doing, for the test's failure message: how long it has run, the CPU it used,
/// its threads' states (with what each waits for on Windows) and the last modules it loaded, which tell how far its
/// start got. Windows PowerShell started and drew its window but ran none of its command in 20 and 30 s while it sat
/// among none of the runner's busiest processes (PseudoTerminalTests and EnvironmentCheckTests, Windows others, PR
/// #760's run 49826942050): working slowly and waiting look alike from outside without this.
/// </summary>
internal static class ProcessSnapshot
{
    public static string Describe(Process process)
    {
        try
        {
            process.Refresh();
            if (process.HasExited)
            {
                return $"pid {process.Id} ended with exit code {process.ExitCode}";
            }

            var up = DateTime.Now - process.StartTime;
            var text = string.Create(
                CultureInfo.InvariantCulture,
                $"pid {process.Id} up {up.TotalSeconds:0.0} s, CPU {process.TotalProcessorTime.TotalMilliseconds:0} ms (user {process.UserProcessorTime.TotalMilliseconds:0}), {process.WorkingSet64 / (1024 * 1024)} MB");
            return text + "; threads: " + Threads(process) + "; " + Modules(process);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return $"pid {process.Id}: {ex.Message}";
        }
    }

    /// <summary>Every process named <paramref name="name"/> that started at or after <paramref name="since"/>.</summary>
    public static string DescribeStartedSince(string name, DateTime since)
    {
        var found = new List<string>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.StartTime >= since.AddSeconds(-1))
                    {
                        found.Add(Describe(process));
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Gone, or not ours to read.
                }
            }
        }

        return found.Count == 0 ? $"no {name} started since the test began" : string.Join(" | ", found);
    }

    private static string Threads(Process process)
    {
        var states = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (ProcessThread thread in process.Threads)
        {
            string state;
            try
            {
                state = thread.ThreadState.ToString();
                if (OperatingSystem.IsWindows() && thread.ThreadState == System.Diagnostics.ThreadState.Wait)
                {
                    state += "/" + thread.WaitReason;
                }
            }
            catch (InvalidOperationException)
            {
                state = "gone";
            }

            states[state] = states.GetValueOrDefault(state) + 1;
        }

        return string.Join(", ", states.Select(s => $"{s.Value} {s.Key}"));
    }

    /// <summary>
    /// Microsoft Defender's engine (<c>MsMpEng</c>), on Windows: the CPU it has used and its working set, or why that
    /// can't be read (a protected process). Windows PowerShell has Defender scan each command before running it (AMSI).
    /// </summary>
    public static string DescribeDefender()
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        var engines = Process.GetProcessesByName("MsMpEng");
        if (engines.Length == 0)
        {
            return "Defender: no MsMpEng running";
        }

        var described = new List<string>();
        foreach (var engine in engines)
        {
            using (engine)
            {
                try
                {
                    described.Add(string.Create(CultureInfo.InvariantCulture, $"pid {engine.Id}, CPU {engine.TotalProcessorTime.TotalSeconds:0.0} s since it started, {engine.WorkingSet64 / (1024 * 1024)} MB"));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    described.Add($"pid {engine.Id} running ({ex.Message})");
                }
            }
        }

        return "Defender: MsMpEng " + string.Join("; ", described);
    }

    private static string Modules(Process process)
    {
        try
        {
            var modules = process.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).ToList();
            // Whether it reached the antimalware scan interface (amsi.dll) and Defender's provider (MpOav.dll, MpClient.dll).
            string[] scanners = ["amsi.dll", "MpOav.dll", "MpClient.dll"];
            var scanning = scanners.Where(s => modules.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
            var scan = OperatingSystem.IsWindows() ? $"; scanners loaded: {(scanning.Count == 0 ? "none" : string.Join(", ", scanning))}" : string.Empty;
            return $"{modules.Count} modules, the last {Math.Min(12, modules.Count)}: {string.Join(", ", modules.TakeLast(12))}{scan}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return "modules: " + ex.Message;
        }
    }
}
