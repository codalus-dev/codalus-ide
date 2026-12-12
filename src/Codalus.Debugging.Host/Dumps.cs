using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Codalus.Debugging.Companion;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Runtime;

namespace Codalus.Debugging.Host;

/// <summary>
/// Dump sessions (M14b): a dump opened with ClrMD, read-only — threads and their managed stacks (with source lines from
/// the modules' portable PDBs when they are on this machine), each thread's exception, heap statistics and objects.
/// </summary>
internal sealed class Dumps : IDisposable
{
    private const int MaxFrames = 200;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly SourceLines _lines = new();
    private int _next;

    public DumpSummary Open(string path)
    {
        var target = DataTarget.LoadDump(path);
        try
        {
            var clr = target.ClrVersions.FirstOrDefault() ?? throw new InvalidOperationException("The dump has no .NET runtime in it.");
            var runtime = InstalledDac(target, clr) is { } dac
                ? clr.CreateRuntime(dac, ignoreMismatch: clr.Version.Major == 0) // ELF and Mach-O runtimes: matched by version folder
                : clr.CreateRuntime(); // ClrMD's symbol server lookup (Windows)
            var id = Interlocked.Increment(ref _next).ToString(CultureInfo.InvariantCulture);
            _sessions[id] = new Session(target, runtime);
            var threads = runtime.Threads.Where(t => t.IsAlive).Select(Thread).ToList();
            return new DumpSummary(
                id,
                path,
                $".NET {RuntimeVersion(clr)}",
                target.DataReader.Architecture.ToString(),
                target.DataReader.ProcessId is var pid && pid != 0 ? pid : null,
                [.. runtime.EnumerateModules().Select(m => m.Name ?? "?").Distinct()],
                threads);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The runtime's version. ClrMD reads it from the module's version resource, which ELF and Mach-O modules don't
    /// have (0.0.0.0): then it is the name of the shared framework folder the runtime was loaded from
    /// (<c>…/shared/Microsoft.NETCore.App/10.0.12/libcoreclr.so</c>).
    /// </summary>
    internal static string RuntimeVersion(ClrInfo clr) =>
        clr.Version.Major > 0 ? clr.Version.ToString()
        : FolderVersion(clr.ModuleInfo.FileName) ?? clr.Version.ToString();

    /// <summary>
    /// The DAC that reads a dump's runtime, from a .NET installation on this machine: ClrMD 4.2 no longer looks beside the
    /// runtime path the dump names (a path the dump file chooses), and asks the symbol server only on Windows. The
    /// installations are the one the host runs on, <c>DOTNET_ROOT</c>'s, the <c>dotnet</c> on the PATH and the default
    /// install folders; the DAC is the one in the shared framework folder of the dump's runtime version. Null for a dump
    /// of another OS or architecture, or a runtime none of them has (a self-contained app's).
    /// </summary>
    internal static string? InstalledDac(DataTarget target, ClrInfo clr)
    {
        var (platform, name) = OperatingSystem.IsWindows() ? (OSPlatform.Windows, "mscordaccore.dll")
            : OperatingSystem.IsMacOS() ? (OSPlatform.OSX, "libmscordaccore.dylib")
            : (OSPlatform.Linux, "libmscordaccore.so");
        if (target.DataReader.TargetPlatform != platform || target.DataReader.Architecture != RuntimeInformation.ProcessArchitecture
            || FolderVersion(clr.ModuleInfo.FileName) is not { } version)
        {
            return null;
        }

        return DotNetRoots().Select(root => Path.Combine(root, "shared", "Microsoft.NETCore.App", version, name)).FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> DotNetRoots()
    {
        // The host's own runtime: <root>/shared/Microsoft.NETCore.App/<version>/.
        yield return Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        foreach (var variable in new[] { "DOTNET_ROOT_" + RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant(), "DOTNET_ROOT" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root)
            {
                yield return root;
            }
        }

        var exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dotnet = Path.Combine(folder, exe);
            if (File.Exists(dotnet))
            {
                var real = File.ResolveLinkTarget(dotnet, returnFinalTarget: true)?.FullName ?? dotnet;
                yield return Path.GetDirectoryName(Path.GetFullPath(real))!;
                break;
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/usr/local/share/dotnet";
        }
        else
        {
            yield return "/usr/share/dotnet";
            yield return "/usr/lib/dotnet";
            yield return "/usr/lib64/dotnet";
        }

        if (home.Length > 0)
        {
            yield return Path.Combine(home, ".dotnet");
        }
    }

    internal static string? FolderVersion(string? runtimePath) =>
        runtimePath is null ? null
        : Path.GetFileName(Path.GetDirectoryName(runtimePath.Replace('\\', '/'))) is { } folder && Version.TryParse(folder.Split('-')[0], out _) ? folder
        : null;

    private DumpThread Thread(ClrThread thread)
    {
        var frames = new List<DumpFrame>();
        var leaf = true;
        foreach (var frame in thread.EnumerateStackTrace().Take(MaxFrames))
        {
            var isLeaf = leaf;
            leaf = false;
            if (frame.Method is not { } method)
            {
                continue; // runtime frames (transitions) have no method
            }

            var ilOffset = IlOffset(method, frame.InstructionPointer, isLeaf);
            var module = method.Type?.Module?.Name;
            var (file, line) = module is null ? (null, null) : _lines.Find(module, method.MetadataToken, ilOffset);
            frames.Add(new DumpFrame(method.Signature ?? $"{method.Type?.Name}.{method.Name}", Path.GetFileName(module ?? "?"), ilOffset, file, line));
        }

        var exception = thread.CurrentException is { } current ? $"{current.Type?.Name}: {current.Message}" : null;
        return new DumpThread(thread.ManagedThreadId, thread.OSThreadId, thread.IsFinalizer, exception, frames);
    }

    /// <summary>
    /// The IL offset of a frame, from the method's IL-to-native map; -1 when the dump doesn't have the map (a dump without
    /// the JIT's data, such as a heap dump: ClrMD's own lookup then answers 0, a wrong line that looks right). A caller's
    /// instruction pointer is the return address, just past its call, so the call is found one byte before it; prolog and
    /// unmapped entries (negative offsets) don't count. The leaf frame (the walk's first, when it is managed) is where the
    /// thread was interrupted, a breakpoint or a fault: its instruction pointer is the current instruction. A thread in
    /// native code starts with a transition frame instead, and its first managed frame holds a return address.
    /// </summary>
    internal static int IlOffset(ClrMethod method, ulong instructionPointer, bool leaf = false)
    {
        var target = leaf ? instructionPointer : instructionPointer - 1;
        var best = -1;
        ulong bestStart = 0;
        foreach (var entry in method.ILOffsetMap)
        {
            if (entry.ILOffset < 0)
            {
                continue;
            }

            // End addresses are exclusive: each range ends where the next one starts.
            if (entry.StartAddress <= target && target < entry.EndAddress)
            {
                return entry.ILOffset;
            }

            // Otherwise the nearest mapped range before the address.
            if (entry.StartAddress <= target && entry.StartAddress >= bestStart)
            {
                (best, bestStart) = (entry.ILOffset, entry.StartAddress);
            }
        }

        return best;
    }

    public DumpHeapResult Heap(string id, int top)
    {
        var heap = Get(id).Runtime.Heap;
        var types = new Dictionary<ulong, (string Name, long Count, long Size)>();
        long objects = 0, size = 0;
        foreach (var obj in heap.EnumerateObjects())
        {
            if (!obj.IsValid || obj.Type is not { } type)
            {
                continue;
            }

            objects++;
            size += (long)obj.Size;
            types[type.MethodTable] = types.TryGetValue(type.MethodTable, out var known)
                ? (known.Name, known.Count + 1, known.Size + (long)obj.Size)
                : (type.Name ?? "?", 1, (long)obj.Size);
        }

        return new DumpHeapResult(objects, size, [.. types.OrderByDescending(t => t.Value.Size).Take(top)
            .Select(t => new DumpHeapType(t.Value.Name, t.Value.Count, t.Value.Size, t.Key))]);
    }

    public ulong[] Instances(string id, ulong methodTable, int max) =>
        [.. Get(id).Runtime.Heap.EnumerateObjects().Where(o => o.IsValid && o.Type?.MethodTable == methodTable).Take(max).Select(o => o.Address)];

    public DumpObject Object(string id, ulong address)
    {
        var heap = Get(id).Runtime.Heap;
        var obj = heap.GetObject(address);
        if (!obj.IsValid || obj.Type is not { } type)
        {
            throw new InvalidOperationException($"There is no object at 0x{address:x}.");
        }

        var fields = new List<DumpField>();
        foreach (var field in type.Fields)
        {
            fields.Add(Field(obj, field));
        }

        return new DumpObject(address, type.Name ?? "?", (long)obj.Size, type.IsString ? obj.AsString(4096) : null, fields);
    }

    private static DumpField Field(ClrObject obj, ClrInstanceField field)
    {
        var name = field.Name ?? "?";
        var type = field.Type?.Name ?? field.ElementType.ToString();
        try
        {
            if (field.IsObjectReference)
            {
                var value = field.ReadObject(obj.Address, interior: false);
                return !value.IsValid || value.IsNull
                    ? new DumpField(name, type, "null", 0)
                    : new DumpField(name, value.Type?.Name ?? type, value.Type?.IsString == true ? Quote(value.AsString(1024)) : $"{{{value.Type?.Name}}} 0x{value.Address:x}", value.Address);
            }

            var text = field.ElementType switch
            {
                ClrElementType.Boolean => field.Read<bool>(obj.Address, false) ? "true" : "false",
                ClrElementType.Char => $"'{field.Read<char>(obj.Address, false)}'",
                ClrElementType.Int8 => field.Read<sbyte>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.UInt8 => field.Read<byte>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.Int16 => field.Read<short>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.UInt16 => field.Read<ushort>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.Int32 => field.Read<int>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.UInt32 => field.Read<uint>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.Int64 => field.Read<long>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.UInt64 => field.Read<ulong>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.Float => field.Read<float>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.Double => field.Read<double>(obj.Address, false).ToString(CultureInfo.InvariantCulture),
                ClrElementType.NativeInt or ClrElementType.Pointer or ClrElementType.FunctionPointer => $"0x{field.Read<nint>(obj.Address, false):x}",
                ClrElementType.NativeUInt => $"0x{field.Read<nuint>(obj.Address, false):x}",
                ClrElementType.Struct => $"{{{type}}}",
                _ => $"({field.ElementType})",
            };
            return new DumpField(name, type, text, 0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            return new DumpField(name, type, $"<{ex.Message}>", 0);
        }
    }

    private static string Quote(string? text) => text is null ? "null" : $"\"{text}\"";

    public bool Close(string id)
    {
        if (_sessions.TryRemove(id, out var session))
        {
            session.Dispose();
            return true;
        }

        return false;
    }

    /// <summary>How long a dump may go without its file growing (or appearing) before the request fails.</summary>
    public static readonly TimeSpan DumpTimeout = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Create Dump: a dump of a running .NET process through its diagnostics port (the runtime starts createdump). A
    /// createdump whose file doesn't appear, or stops growing, for <paramref name="timeout"/> is ended: on macOS it
    /// waits while the system's developer-tools password prompt is open. One still writing goes on: a full dump on
    /// macOS is about 5.7 GB even of a small program, and an Intel Mac runner wrote 3.9 GB of it in the 3 minutes that
    /// used to be the whole limit (Intel Mac smoke, run 48707428435).
    /// </summary>
    public static async Task<CreateDumpResult> CreateAsync(int processId, string path, string kind, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var type = kind switch
        {
            "mini" => DumpType.Normal,
            "triage" => DumpType.Triage,
            "full" => DumpType.Full,
            _ => DumpType.WithHeap,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // The synchronous WriteDump (the call proven on every OS), on its own thread so the wait can be bounded: a
        // createdump that stalls (on macOS, while a password prompt waits) is ended after the timeout, which frees the thread.
        // A createdump that fails reading a page that went away while it ran (seen once on macOS) gets one more try.
        var write = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    new DiagnosticsClient(processId).WriteDump(type, path, logDumpGeneration: false);
                }
                catch (DiagnosticsClientException ex) when (ex.Message.Contains("reading memory", StringComparison.OrdinalIgnoreCase))
                {
                    new DiagnosticsClient(processId).WriteDump(type, path, logDumpGeneration: false);
                }
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await WhileWritingAsync(write, path, timeout, cancellationToken, () => CreatedumpWork(processId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // Slow or stalled: what createdump had written, and whether it still ran (a dump timed out once on a loaded
            // Mac with nothing more to go on, M55's validation).
            var progress = Progress(path, processId) + SampleCreatedumps(processId, path);
            EndCreatedump(processId);
            _ = write.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); // its ended createdump's error
            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new TimeoutException(DumpAdvice.NotWrittenWithin(timeout, progress));
        }

        return new CreateDumpResult(path, new FileInfo(path).Length);
    }

    /// <summary>
    /// Waits for <paramref name="write"/> while the dump at <paramref name="path"/> keeps growing; throws
    /// <see cref="TimeoutException"/> once it hasn't appeared, or hasn't grown, for <paramref name="timeout"/>.
    /// Before the file appears, createdump's own work counts too: <paramref name="work"/> is its CPU time so far (null
    /// when it can't be read), and while that grows the wait goes on, for three times <paramref name="timeout"/> at most.
    /// On the Intel Mac runner createdump spent over 3 minutes walking the program's memory, using the CPU all along
    /// (2:42 of CPU time in 3:01, state R), before it opened the file (run 48972819811).
    /// </summary>
    internal static async Task WhileWritingAsync(Task write, string path, TimeSpan timeout, CancellationToken cancellationToken, Func<TimeSpan?>? work = null)
    {
        var poll = timeout < TimeSpan.FromSeconds(1) ? timeout : TimeSpan.FromSeconds(1);
        var size = -1L;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var grew = started;
        TimeSpan? worked = null;
        while (true)
        {
            try
            {
                await write.WaitAsync(poll, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException)
            {
            }

            var now = File.Exists(path) ? new FileInfo(path).Length : -1L;
            if (now > size)
            {
                size = now;
                grew = System.Diagnostics.Stopwatch.GetTimestamp();
                continue;
            }

            // No file yet: createdump still working (its CPU time grew by a tenth of the poll or more) is progress, until
            // twice the limit, so a createdump that never writes fails by three times the limit.
            if (now < 0 && work?.Invoke() is { } cpu)
            {
                var working = worked is { } before && cpu - before >= poll / 10;
                worked = cpu;
                if (working && System.Diagnostics.Stopwatch.GetElapsedTime(started) < timeout * 2)
                {
                    grew = System.Diagnostics.Stopwatch.GetTimestamp();
                    continue;
                }
            }

            if (System.Diagnostics.Stopwatch.GetElapsedTime(grew) >= timeout)
            {
                throw new TimeoutException();
            }
        }
    }

    /// <summary>The CPU time of the request's createdump processes so far; null when there's none or it can't be read.</summary>
    private static TimeSpan? CreatedumpWork(int processId)
    {
        TimeSpan? total = null;
        foreach (var process in Createdumps(processId))
        {
            using (process)
            {
                try
                {
                    total = (total ?? TimeSpan.Zero) + process.TotalProcessorTime;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
            }
        }

        return total;
    }

    /// <summary>How far a dump got: its file's size so far, and the request's createdump and how long it ran.</summary>
    private static string Progress(string path, int processId)
    {
        var written = File.Exists(path) ? $"{new FileInfo(path).Length / 1024 / 1024} MB written" : "no file yet";
        var running = new List<string>();
        foreach (var process in Createdumps(processId))
        {
            using (process)
            {
                try
                {
                    running.Add($"{(DateTime.Now - process.StartTime).TotalSeconds:0} s");
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }

        return written + (running.Count > 0 ? $", createdump running for {string.Join(", ", running)}" : ", no createdump running");
    }

    /// <summary>
    /// macOS: where the request's createdump is, before it's ended: the system's <c>sample</c> records its native stacks for
    /// 2 seconds into <c>&lt;dump&gt;.createdump-&lt;pid&gt;.txt</c>, and the innermost frames of its main thread are named.
    /// On the Intel Mac runner createdump now and then ran 3 minutes without creating its file, with developer tools
    /// access granted and the machine idle (memory 88% free, runs 48733025241 and 48769541126), where other runs wrote the
    /// same 5.3 GB dump in under 2 minutes. When <c>sample</c> can't attach (run 48960027984 said only "no sample"), what it
    /// wrote says why, and <c>ps</c> before and after it says whether createdump was working (its CPU time grew) or waiting
    /// (its state). The last minutes of the system log about task port access, which createdump asks for before it opens
    /// its file, go into <c>&lt;dump&gt;.createdump-log.txt</c>. Empty elsewhere.
    /// </summary>
    private static string SampleCreatedumps(int processId, string path)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/sample"))
        {
            return string.Empty;
        }

        var found = new List<string>();
        foreach (var process in Createdumps(processId))
        {
            using (process)
            {
                var id = process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var file = $"{path}.createdump-{id}.txt";
                try
                {
                    var before = PsState(id);
                    var (exit, output) = RunTool("/usr/bin/sample", [id, "2", "10", "-mayDie", "-file", file], TimeSpan.FromSeconds(90)); // 20 s ended it before its report, symbolicating (run 48972819811)
                    var after = PsState(id);
                    found.Add(File.Exists(file)
                        ? $"{Path.GetFileName(file)} ({MainThreadTop(File.ReadAllLines(file))})"
                        : $"no sample of {id} (sample {exit}: {output}); ps before and after it: {before} / {after}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    found.Add($"no sample of {id} ({ex.Message})");
                }
            }
        }

        if (found.Count == 0)
        {
            return string.Empty;
        }

        var log = $"{path}.createdump-log.txt";
        try
        {
            var (_, text) = RunTool(
                "/usr/bin/log",
                ["show", "--last", "5m", "--style", "compact", "--predicate", "process == \"taskgated\" OR process == \"taskgated-helper\" OR process == \"authd\" OR eventMessage CONTAINS[c] \"createdump\""],
                TimeSpan.FromSeconds(30), keep: int.MaxValue);
            File.WriteAllText(log, text);
            found.Add($"the system log's task port lines: {Path.GetFileName(log)} ({text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} lines)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            found.Add($"no system log ({ex.Message})");
        }

        return "; createdump's stacks: " + string.Join(", ", found);
    }

    /// <summary><c>ps</c>'s state, CPU time, wait channel and age of one process: "S 0:00.12 - 03:01", or what went wrong.</summary>
    private static string PsState(string id)
    {
        var (exit, output) = RunTool("/bin/ps", ["-o", "stat=,time=,wchan=,etime=", "-p", id], TimeSpan.FromSeconds(10));
        return exit == 0 ? output : $"ps {exit}: {output}";
    }

    /// <summary>
    /// Runs a system tool to its end, or ends it after <paramref name="limit"/>: its exit code (-1 when it was ended) and
    /// what it wrote, standard output then standard error, on one line, at most <paramref name="keep"/> characters.
    /// </summary>
    private static (int Exit, string Output) RunTool(string tool, IEnumerable<string> arguments, TimeSpan limit, int keep = 300)
    {
        var start = new System.Diagnostics.ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        var exited = process.WaitForExit(limit);
        if (!exited)
        {
            process.Kill();
            process.WaitForExit();
        }

        var text = (output.Wait(TimeSpan.FromSeconds(5)) ? output.Result : string.Empty) + (error.Wait(TimeSpan.FromSeconds(5)) ? error.Result : string.Empty);
        text = keep == int.MaxValue ? text : string.Join(' ', text.Split((char[])['\n', '\r'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return (exited ? process.ExitCode : -1, text.Length > keep ? text[..keep] + "…" : text);
    }

    /// <summary>The innermost frames of the first thread in a <c>sample</c> report: its deepest lines before the next thread.</summary>
    internal static string MainThreadTop(IReadOnlyList<string> report)
    {
        var start = -1;
        for (var i = 0; i < report.Count; i++)
        {
            if (report[i].StartsWith("Call graph:", StringComparison.Ordinal))
            {
                start = i + 2; // past the first thread's own line
                break;
            }
        }

        var frames = new List<string>();
        for (var i = start; start > 0 && i < report.Count; i++)
        {
            var line = report[i];
            if (line.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(line, @"^\s{4}\d+ Thread_"))
            {
                break;
            }

            var frame = System.Text.RegularExpressions.Regex.Replace(line, @"^[\s+!:|]*\d+\s+", string.Empty);
            frames.Add(System.Text.RegularExpressions.Regex.Replace(frame, @"\s+\[0x[0-9a-f]+\].*$", string.Empty).Trim());
        }

        return frames.Count == 0 ? "no stack read" : "main thread: " + string.Join(" ← ", frames.TakeLast(4).Reverse());
    }

    /// <summary>Ends the request's createdump.</summary>
    private static void EndCreatedump(int processId)
    {
        foreach (var process in Createdumps(processId))
        {
            using (process)
            {
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Gone, or not ours to inspect.
                }
            }
        }
    }

    /// <summary>
    /// The createdump of a dump of <paramref name="processId"/>: the dumped process starts it, as its child. Taking every
    /// createdump started since the request, a request that timed out also ended one writing another program's crash
    /// dump, and that dump was cut short (macOS CI, run 41254533905).
    /// </summary>
    private static List<System.Diagnostics.Process> Createdumps(int processId)
    {
        var found = new List<System.Diagnostics.Process>();
        foreach (var child in Codalus.Platform.ProcessTree.Children(processId))
        {
            try
            {
                var process = System.Diagnostics.Process.GetProcessById(child);
                if (process.ProcessName == "createdump")
                {
                    found.Add(process);
                }
                else
                {
                    process.Dispose();
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // Gone.
            }
        }

        return found;
    }

    private Session Get(string id) => _sessions.TryGetValue(id, out var session) ? session : throw new InvalidOperationException($"No dump session {id}.");

    public void Dispose()
    {
        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }

        _sessions.Clear();
        _lines.Dispose();
    }

    private sealed record Session(DataTarget Target, ClrRuntime Runtime) : IDisposable
    {
        public void Dispose()
        {
            Runtime.Dispose();
            Target.Dispose();
        }
    }
}
