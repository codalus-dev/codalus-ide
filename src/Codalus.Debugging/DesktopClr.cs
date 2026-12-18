using System.Reflection.PortableExecutable;
using System.Text;

namespace Codalus.Debugging;

/// <summary>
/// The desktop CLR (.NET Framework) as the debugger sees it (M43b, ADR 0076): which programs and processes run on it,
/// whether their bitness matches the debugger's, and the command line ICorDebug starts them with. The adapter itself
/// is <c>codalus-debughost --netfx-dap</c>.
/// </summary>
public static class DesktopClr
{
    /// <summary>The debug companion host's argument that runs the desktop-CLR debugger adapter over DAP on stdio.</summary>
    public const string AdapterArgument = "--netfx-dap";

    /// <summary>The desktop CLR 4 (.NET Framework 4.x): <c>clr.dll</c>.</summary>
    public const string Clr4 = "clr.dll";

    /// <summary>The desktop CLR 2 (.NET Framework 2.0 to 3.5): <c>mscorwks.dll</c>.</summary>
    public const string Clr2 = "mscorwks.dll";

    /// <summary>CoreCLR (.NET Core, .NET 5 and later) on Windows: <c>coreclr.dll</c>.</summary>
    public const string CoreClr = "coreclr.dll";

    /// <summary>
    /// Whether <paramref name="path"/> is a managed executable: a PE image with a CLI header (an <c>.exe</c> built for
    /// .NET Framework). .NET Core and .NET 5+ programs start through a native apphost or <c>dotnet</c>, so a managed
    /// <c>.exe</c> is a desktop-CLR (or Mono) program.
    /// </summary>
    public static bool IsManagedExecutable(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            return pe.PEHeaders.CorHeader is not null && !pe.PEHeaders.IsDll;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a managed executable runs as a 32-bit process on 64-bit Windows: built for x86, or AnyCPU with
    /// Prefer32Bit. A 32-bit debugger debugs it (M58b: the debugger's <c>win-x86</c> bundle).
    /// </summary>
    public static bool Runs32Bit(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var headers = pe.PEHeaders;
            return headers.CorHeader is { } cor
                && ((cor.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit)) != 0 || (headers.CoffHeader.Machine == Machine.I386 && (cor.Flags & CorFlags.ILOnly) == 0));
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Whether a running process is such a program, by its executable.</summary>
    public static bool Runs32Bit(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.MainModule?.FileName is { } path && Runs32Bit(path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a managed executable runs as x64 on Windows on Arm, under emulation: built for x64, or AnyCPU without an
    /// application manifest that names arm64 among its <c>supportedArchitectures</c> (<c>PreferNativeArm64</c>), which
    /// .NET Framework runs as x64 there by default. A 32-bit program (x86, Prefer32Bit) and an Arm64 one don't. Read from
    /// the file alone: the caller asks only on Windows on Arm.
    /// </summary>
    public static bool RunsAsX64OnArm64(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var headers = pe.PEHeaders;
            if (headers.CorHeader is not { } cor || (cor.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit)) != 0)
            {
                return false;
            }

            return headers.CoffHeader.Machine switch
            {
                Machine.Amd64 => true,
                Machine.I386 when (cor.Flags & CorFlags.ILOnly) != 0 => !(Manifest(pe) is { } manifest && ManifestNamesArm64(manifest)),
                _ => false,
            };
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Whether a running process is such a program, by its executable.</summary>
    public static bool RunsAsX64OnArm64(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.MainModule?.FileName is { } path && RunsAsX64OnArm64(path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether an application manifest lists arm64 in <c>supportedArchitectures</c>
    /// (<c>&lt;supportedArchitectures&gt;amd64 arm64&lt;/supportedArchitectures&gt;</c>, what MSBuild's
    /// <c>PreferNativeArm64</c> writes), UTF-8 or UTF-16.
    /// </summary>
    internal static bool ManifestNamesArm64(byte[] manifest) =>
        NamesArm64(Encoding.UTF8.GetString(manifest)) || NamesArm64(Encoding.Unicode.GetString(manifest));

    private static bool NamesArm64(string text)
    {
        const string Open = "supportedArchitectures>";
        var start = text.IndexOf(Open, StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        start += Open.Length;
        var end = text.IndexOf('<', start);
        return end > start && text.AsSpan(start, end - start).Contains("arm64", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The application manifest in an executable's resources (<c>RT_MANIFEST</c>, type 24), as Windows reads it: the
    /// resource directory's type, name and language levels down to the first data entry. Null when it has none. Only
    /// the resources are read: the file's other bytes (its string literals) can hold the same words.
    /// </summary>
    internal static byte[]? Manifest(PEReader pe)
    {
        const int RtManifest = 24;
        var directory = pe.PEHeaders.PEHeader?.ResourceTableDirectory ?? default;
        if (directory.RelativeVirtualAddress == 0 || directory.Size == 0)
        {
            return null;
        }

        var resources = pe.GetSectionData(directory.RelativeVirtualAddress).GetContent().AsSpan().ToArray();
        if (resources.Length < directory.Size)
        {
            return null;
        }

        // An IMAGE_RESOURCE_DIRECTORY (16 bytes, then its named and its numbered entries' counts at 12 and 14), whose
        // 8-byte entries name an id (or a string) and an offset: its high bit set, another directory's.
        int? Entry(int offset, int? id)
        {
            if (offset + 16 > resources.Length)
            {
                return null;
            }

            var count = BitConverter.ToUInt16(resources.AsSpan(offset + 12)) + BitConverter.ToUInt16(resources.AsSpan(offset + 14));
            for (var i = 0; i < count; i++)
            {
                var at = offset + 16 + (i * 8);
                if (at + 8 > resources.Length)
                {
                    return null;
                }

                var name = BitConverter.ToUInt32(resources.AsSpan(at));
                if (id is null || ((name & 0x8000_0000) == 0 && name == id))
                {
                    return (int)BitConverter.ToUInt32(resources.AsSpan(at + 4));
                }
            }

            return null;
        }

        if (Entry(0, RtManifest) is not { } names || (names & int.MinValue) == 0
            || Entry(names & int.MaxValue, null) is not { } languages || (languages & int.MinValue) == 0
            || Entry(languages & int.MaxValue, null) is not { } data || (data & int.MinValue) != 0 || data + 8 > resources.Length)
        {
            return null;
        }

        // An IMAGE_RESOURCE_DATA_ENTRY: the data's RVA and size.
        var rva = (int)BitConverter.ToUInt32(resources.AsSpan(data));
        var size = (int)BitConverter.ToUInt32(resources.AsSpan(data + 4));
        var bytes = pe.GetSectionData(rva).GetContent().AsSpan();
        return size > 0 && size <= bytes.Length ? bytes[..size].ToArray() : null;
    }

    /// <summary>
    /// Why a managed executable can't be debugged by a debugger of this architecture on Windows on Arm (ICorDebug debugs
    /// processes of its own architecture): an x64 program (<see cref="RunsAsX64OnArm64(string)"/>) under the Arm64
    /// debugger, or an Arm64 one under the x64 debugger; null when it can, or the machine isn't Windows on Arm.
    /// </summary>
    public static string? ArchitectureProblem(string path, System.Runtime.InteropServices.Architecture debugger, System.Runtime.InteropServices.Architecture machine)
    {
        if (machine != System.Runtime.InteropServices.Architecture.Arm64 || Runs32Bit(path))
        {
            return null;
        }

        var name = Path.GetFileName(path);
        var x64 = RunsAsX64OnArm64(path);
        if (x64 && debugger == System.Runtime.InteropServices.Architecture.Arm64)
        {
            return $"{name} runs as x64 under emulation on Windows on Arm (as .NET Framework runs an AnyCPU program there unless it prefers Arm64), and the .NET Framework debugger here debugs Arm64 processes only. Install the debugger for x64 .NET Framework programs from the Components page, or set <PreferNativeArm64>true</PreferNativeArm64> (or PlatformTarget ARM64) to debug it.";
        }

        if (!x64 && debugger == System.Runtime.InteropServices.Architecture.X64)
        {
            return $"{name} runs as Arm64, and this .NET Framework debugger is the x64 one.";
        }

        return null;
    }

    /// <summary>
    /// Why a managed executable can't be debugged by a debugger of this bitness (ICorDebug debugs processes of its own
    /// bitness): a 32-bit one (x86, or AnyCPU with Prefer32Bit) under a 64-bit debugger, or an x64 one under a 32-bit
    /// debugger; null when it can.
    /// </summary>
    public static string? BitnessProblem(string path, bool debugger64)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var headers = pe.PEHeaders;
            if (headers.CorHeader is not { } cor)
            {
                return null;
            }

            var requires32 = (cor.Flags & CorFlags.Requires32Bit) != 0 || (headers.CoffHeader.Machine == Machine.I386 && (cor.Flags & CorFlags.ILOnly) == 0);
            var prefers32 = (cor.Flags & CorFlags.Prefers32Bit) != 0;
            var name = Path.GetFileName(path);
            if (debugger64 && (requires32 || prefers32))
            {
                return $"{name} runs as a 32-bit process ({(prefers32 ? "AnyCPU with Prefer32Bit" : "x86")}), and the .NET Framework debugger here debugs 64-bit processes only. Install the debugger for 32-bit .NET Framework programs from the Components page, or set <Prefer32Bit>false</Prefer32Bit> (or PlatformTarget AnyCPU or x64) to debug it.";
            }

            if (!debugger64 && headers.PEHeader?.Magic == PEMagic.PE32Plus)
            {
                return $"{name} is a 64-bit program, and this debugger is 32-bit.";
            }

            return null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The desktop CLR a process has loaded (<see cref="Clr4"/> or <see cref="Clr2"/>), on Windows; null when it runs
    /// CoreCLR (<c>coreclr.dll</c> wins: a .NET process that also loaded the desktop CLR is debugged by netcoredbg), none,
    /// or its modules can't be read.
    /// </summary>
    public static string? LoadedRuntime(System.Diagnostics.Process process) => LoadedRuntime(process.Id);

    /// <inheritdoc cref="LoadedRuntime(System.Diagnostics.Process)"/>
    public static string? LoadedRuntime(int processId) =>
        OperatingSystem.IsWindows() && Codalus.Platform.ProcessModules.Names(processId) is { } modules ? RuntimeOf(modules) : null;

    /// <summary>
    /// The desktop CLR among a process's module file names (<see cref="Clr4"/>, else <see cref="Clr2"/>, lowercase); null
    /// when there's none or <c>coreclr.dll</c> is there too (a .NET process that loaded the desktop CLR is netcoredbg's).
    /// </summary>
    public static string? RuntimeOf(IEnumerable<string> moduleNames)
    {
        string? found = null;
        foreach (var name in moduleNames)
        {
            if (string.Equals(name, CoreClr, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (string.Equals(name, Clr4, StringComparison.OrdinalIgnoreCase) || (found is null && string.Equals(name, Clr2, StringComparison.OrdinalIgnoreCase)))
            {
                found = name.ToLowerInvariant();
            }
        }

        return found;
    }

    /// <summary>Whether process <paramref name="processId"/> runs the desktop CLR (Attach to Process sends it to the desktop-CLR adapter).</summary>
    public static bool RunsDesktopClr(int processId) => LoadedRuntime(processId) is not null;

    /// <summary>A Windows command line for <paramref name="program"/> and its arguments, quoted as the C runtime parses them.</summary>
    public static string CommandLine(string program, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        Append(builder, program);
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            Append(builder, argument);
        }

        return builder.ToString();
    }

    private static void Append(StringBuilder builder, string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            builder.Append(argument);
            return;
        }

        builder.Append('"');
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
            }
            else
            {
                builder.Append('\\', backslashes);
            }

            backslashes = 0;
            builder.Append(c);
        }

        builder.Append('\\', backslashes * 2).Append('"');
    }
}
