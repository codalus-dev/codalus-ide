using System.Diagnostics;
using System.Globalization;
using System.Text;
using Codalus.Platform;

namespace Codalus.Shell.Infrastructure;

/// <summary>
/// What a failure of the smoke adds so that it explains itself when it doesn't reproduce: a build wait that timed out
/// says what the build host logged last and which of the IDE's processes still ran; an error toast hidden before a
/// picture says the exception behind it.
/// </summary>
internal sealed partial class SmokeTest
{
    /// <summary>
    /// The channels a run's first failed step prints, by id: the language services', the build host's, and the IDE's own
    /// log (where <c>App.OnUnhandledException</c> writes <c>[unhandled]</c> with the stack). They were matched by their
    /// names, and the IDE's log is named "Codalus IDE", not "Log", so a failed step never printed it.
    /// </summary>
    internal static readonly string[] FailureLogIds = ["codalus.languages", "codalus.buildhost", "codalus.log"];

    /// <summary>The <see cref="FailureLogIds"/> channels <paramref name="output"/> has, in that order.</summary>
    internal static IEnumerable<Workbench.Output.OutputChannel> FailureLogs(Workbench.Output.OutputService output) =>
        FailureLogIds.Select(id => output.Channels.FirstOrDefault(c => c.Id == id)).OfType<Workbench.Output.OutputChannel>();

    /// <summary>The heading of <see cref="BuildWaitDiagnostics"/>: a failure that has it already isn't given it twice.</summary>
    private const string BuildWaitHeading = "--- The Build Host log (the end) ---";

    /// <summary>
    /// For a build wait that timed out (or a step that failed while a build ran): the build host's last log lines and the
    /// IDE's child processes with their command lines. The Mac's web.scaffolding (2026-11-18) waited 420 s for the
    /// Client project's restore and build with Grpc.Tools, its output stopped after "All projects are up-to-date for
    /// restore", and nothing said what the build host was doing or what it had started.
    /// </summary>
    private string BuildWaitDiagnostics()
    {
        var log = shell.Workbench.Output.Channels.FirstOrDefault(c => c.Id == "codalus.buildhost")?.GetText() ?? "(no Build Host channel)";
        return $"\n{BuildWaitHeading}\n{Tail(log, 3000)}\n--- The IDE's child processes ---\n{ChildProcesses()}";
    }

    /// <summary>
    /// The processes this one started, and theirs, indented under their parent, each with how long it has run and its
    /// command line (<see cref="ProcessTree.Children"/>; the command lines from <c>/proc</c> on Linux, one <c>ps</c> on
    /// macOS, the image name on Windows, where reading another process's command line needs its memory).
    /// </summary>
    internal static string ChildProcesses()
    {
        var tree = new List<(int Id, int Depth)>();
        void Walk(int parent, int depth)
        {
            foreach (var child in ProcessTree.Children(parent))
            {
                if (tree.Count >= 200 || tree.Exists(p => p.Id == child))
                {
                    return;
                }

                tree.Add((child, depth));
                Walk(child, depth + 1);
            }
        }

        Walk(Environment.ProcessId, 0);
        if (tree.Count == 0)
        {
            return "(none)";
        }

        var described = Describe([.. tree.Select(p => p.Id)]);
        var text = new StringBuilder();
        foreach (var (id, depth) in tree)
        {
            var line = $"{new string(' ', 2 * depth)}{id.ToString(CultureInfo.InvariantCulture)} {described.GetValueOrDefault(id, "(ended)")}";
            text.AppendLine(line.Length > 400 ? line[..400] + "…" : line);
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Each process's running time and command line, by id; a process that ended meanwhile is left out.</summary>
    private static Dictionary<int, string> Describe(IReadOnlyList<int> ids)
    {
        var described = new Dictionary<int, string>();
        if (OperatingSystem.IsMacOS())
        {
            // One ps for all of them (-ww: the whole command line), bounded: ps blocks while ReportCrash holds a process.
            var output = RunTool("ps", TimeSpan.FromSeconds(15), "-ww", "-o", "pid=,etime=,command=", "-p", string.Join(',', ids.Select(i => i.ToString(CultureInfo.InvariantCulture))));
            foreach (var row in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = row.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    var rest = parts[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    described[id] = rest.Length == 2 ? $"(running {rest[0]}) {rest[1]}" : parts[1];
                }
            }

            return described;
        }

        foreach (var id in ids)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                var running = $"(running {DateTime.Now - process.StartTime:hh\\:mm\\:ss})";
                described[id] = OperatingSystem.IsLinux() && File.Exists($"/proc/{id}/cmdline")
                    ? $"{running} {File.ReadAllText($"/proc/{id}/cmdline").Replace('\0', ' ').TrimEnd()}"
                    : $"{running} {process.ProcessName}";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                // It ended, or isn't ours to read.
            }
        }

        return described;
    }

    /// <summary>
    /// macOS: the system's <c>sample</c> records each process's native stacks for 2 seconds into
    /// <c>&lt;name&gt;-&lt;process id&gt;.txt</c> in the logs folder, without waiting; says which, or null elsewhere.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "ps and dotnet-stack, for a failed step's diagnostics; CI sets the variables for the run")]
    private string? SampleNative(string name, IEnumerable<int> processIds)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/sample"))
        {
            return null;
        }

        var files = new List<string>();
        foreach (var id in processIds.Distinct())
        {
            var file = $"{name}-{id.ToString(CultureInfo.InvariantCulture)}.txt";
            try
            {
                Directory.CreateDirectory(shell.Paths.Logs);
                var start = new ProcessStartInfo("/usr/bin/sample") { UseShellExecute = false };
                foreach (var argument in new[] { id.ToString(CultureInfo.InvariantCulture), "2", "10", "-mayDie", "-file", Path.Combine(shell.Paths.Logs, file) })
                {
                    start.ArgumentList.Add(argument);
                }

                if (Process.Start(start) is { } sampler)
                {
                    sampler.EnableRaisingEvents = true;
                    sampler.Exited += (_, _) => sampler.Dispose();
                    files.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                files.Add($"{file} not taken ({ex.Message})");
            }
        }

        return files.Count == 0 ? null : "sampled into " + string.Join(", ", files) + " in the logs";
    }

    /// <summary>
    /// The machine when a step failed: free memory, swap, load, the room in the temporary folder (where the debugger steps
    /// write full dumps) and the largest processes. The Intel Mac's smoke test failed three steps of one run on time (a dump
    /// that didn't start writing in 180 s, a server under netcoredbg that didn't answer, the sweep's UI thread "swapped"),
    /// and the job's samples of the memory every 30 s aren't kept once it ends (run 48733025241).
    /// </summary>
    private static string MachineState()
    {
        var limit = TimeSpan.FromSeconds(10);
        var parts = new List<string>();
        if (OperatingSystem.IsMacOS())
        {
            parts.Add($"memory {RunTool("sysctl", limit, "-n", "kern.memorystatus_level").Trim()}% free");
            parts.Add($"swap {RunTool("sysctl", limit, "-n", "vm.swapusage").Trim()}");
            parts.Add($"load {RunTool("sysctl", limit, "-n", "vm.loadavg").Trim().Trim('{', '}').Trim()}");
        }
        else if (OperatingSystem.IsLinux())
        {
            parts.Add(string.Join(", ", File.ReadLines("/proc/meminfo").Where(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal) || l.StartsWith("SwapFree:", StringComparison.Ordinal))
                .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\s+", " "))));
            parts.Add("load " + File.ReadAllText("/proc/loadavg").Trim());
        }

        if (!OperatingSystem.IsWindows())
        {
            var df = RunTool("df", limit, "-Pk", Path.GetTempPath()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (df.Length > 1 && df[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 3 } columns && long.TryParse(columns[3], out var kilobytes))
            {
                parts.Add($"{kilobytes / (1024.0 * 1024):F1} GB left in the temporary folder");
            }
        }

        parts.Add(Memory());
        return string.Join("; ", parts);
    }

    /// <summary>
    /// Runs a tool that starts nothing (ps, dotnet-stack) and returns what it printed, or why it couldn't run. It's ended
    /// alone after <paramref name="limit"/>: ending a process tree lists the system's processes, which is what blocks when
    /// ps does (the macOS runner, blazor.wasmDebug).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "ps and dotnet-stack, for a failed step's diagnostics; CI sets the variables for the run")]
    private static string RunTool(string program, TimeSpan limit, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(limit))
            {
                process.Kill();
                return "(timed out)";
            }

            return output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return $"({program}: {ex.Message})";
        }
    }

    /// <summary>What <c>App.OnUnhandledException</c> logs before each exception, and starts its error toast with.</summary>
    private const string UnhandledEntry = "[unhandled] ";

    internal const string UnhandledToast = "An unexpected error occurred: ";

    /// <summary>
    /// The exception behind an error toast, from the IDE's log: <c>App.OnUnhandledException</c> logs
    /// <c>[unhandled] {exception}</c> with its stack and shows only its message, and the smoke doesn't save that log. The
    /// latest entry whose text has the toast's message; for "An unexpected error occurred" with none that has it, the
    /// latest entry, said so; null when there's none to show. An entry ends at the next line that starts another entry
    /// (<c>[</c>), at most 6000 characters. debug.remote's picture (the Mac's smoke, 2026-11-18) hid "An unexpected error
    /// occurred: Collection was modified; enumeration operation may not execute", and no stack was kept.
    /// </summary>
    internal static string? UnhandledBehind(string log, string toastMessage)
    {
        var message = toastMessage.StartsWith(UnhandledToast, StringComparison.Ordinal) ? toastMessage[UnhandledToast.Length..] : toastMessage;
        string? latest = null;
        for (var at = log.LastIndexOf(UnhandledEntry, StringComparison.Ordinal); at >= 0; at = at == 0 ? -1 : log.LastIndexOf(UnhandledEntry, at - 1, StringComparison.Ordinal))
        {
            if (at > 0 && log[at - 1] != '\n')
            {
                continue; // inside a line: not an entry's start
            }

            var entry = Entry(log, at);
            if (message.Length > 0 && entry.Contains(message.Trim(), StringComparison.Ordinal))
            {
                return entry;
            }

            latest ??= entry;
        }

        return latest is not null && toastMessage.StartsWith(UnhandledToast, StringComparison.Ordinal)
            ? "(the latest unhandled exception logged; its message isn't the toast's)\n" + latest
            : null;

        static string Entry(string log, int start)
        {
            var end = log.Length;
            for (var line = log.IndexOf('\n', start); line >= 0 && line + 1 < log.Length; line = log.IndexOf('\n', line + 1))
            {
                if (log[line + 1] == '[')
                {
                    end = line;
                    break;
                }
            }

            var entry = log[start..end].TrimEnd();
            return entry.Length > 6000 ? entry[..6000] + "…" : entry;
        }
    }
}
